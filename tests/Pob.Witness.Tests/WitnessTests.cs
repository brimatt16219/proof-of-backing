using Pob.Core;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;
using Pob.Core.Log;
using Pob.Core.Reports;
using Pob.Publisher;
using Pob.Publisher.Tests;
using Pob.Verifier;

namespace Pob.Witness.Tests;

public sealed class WitnessTests : IDisposable
{
    private readonly PublisherFixture _f = new();
    private readonly EcdsaSigner _key = EcdsaSigner.Generate();
    private readonly List<ForkEvidence> _saved = [];

    public WitnessTests()
    {
        File.WriteAllBytes(At("w1.jwks.json"), new Jwks([_key.PublicKey]).ToCanonicalJson());
        _f.SaveConfig(_f.Config with { Witnesses = [new WitnessFile("w1", "w1.jwks.json")] });
    }

    public void Dispose()
    {
        _key.Dispose();
        _f.Dispose();
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string At(string name) => Path.Combine(_f.Root, name);

    private async Task<WitnessResult> CosignAsync(ISigner? signer = null, string id = "w1", string program = PublisherFixture.ProgramId)
    {
        using var store = WitnessStore.Open(At("state.json"), id);
        return await new CheckpointWitness(store, signer ?? _key, _f.Clock, _saved.Add).CosignAsync(new FolderPublicSource(_f.ProgramFolder), program, Cancel);
    }

    private void PublishDays(int from, int count)
    {
        for (var day = from; day < from + count; day++)
        {
            _f.Publish(Timestamp.From(PublisherFixture.DayOne.Value.AddDays(day)));
            _f.Clock.Advance(TimeSpan.FromDays(1));
        }
    }

    /// <summary>Throws the published days away and publishes others, as a fintech showing a second view would.</summary>
    private void PublishOtherView(int count)
    {
        Directory.Delete(_f.Folders.PublicOut, recursive: true);
        Directory.Delete(_f.Folders.ProofsOut, recursive: true);
        Directory.Delete(_f.Folders.EscrowOut, recursive: true);
        for (var day = 0; day < count; day++)
        {
            _f.Publish(Timestamp.From(PublisherFixture.DayOne.Value.AddDays(day)), ledger: [new("cus_000001", 1)]);
        }
    }

    private void Save(WitnessResult result)
    {
        var path = Path.Combine(_f.ProgramFolder, PublicPaths.Cosignature(result.Seq, "w1"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, result.Cosignature);
    }

    private Task<VerificationReport> VerifyAsync(int quorum, IReadOnlyList<ProgramWitness>? known = null) =>
        new LogVerifier(new FolderPublicSource(_f.ProgramFolder)).VerifyAsync(PublisherFixture.ProgramId, 0, quorum, known, new VerifySettings(PublisherFixture.DayOne.Value.AddHours(5)), Cancel);

    [Fact]
    public async Task First_checkpoint_is_cosigned_and_counts_toward_the_quorum()
    {
        PublishDays(0, 1);
        (await VerifyAsync(1)).Status.ShouldBe(ReportStatus.Invalid);

        var result = await CosignAsync();
        result.Seq.ShouldBe(0);
        Save(result);

        (await VerifyAsync(1)).Status.ShouldBe(ReportStatus.Pass);
        (await VerifyAsync(2)).Checks.Single(c => c.Id == "log.witness_quorum").Detail.ShouldContain("1 of 2");
    }

    [Fact]
    public async Task Growing_logs_are_followed_and_every_position_is_remembered()
    {
        PublishDays(0, 2);
        (await CosignAsync()).Seq.ShouldBe(1);
        PublishDays(2, 2);
        (await CosignAsync()).Seq.ShouldBe(3);

        using var store = WitnessStore.Open(At("state.json"), "w1");
        store.Find(PublisherFixture.ProgramId)!.Seen.Select(s => s.Seq).ShouldBe([1, 3]);
        store.Find("other").ShouldBeNull();
    }

    [Fact]
    public async Task Cosigning_the_same_checkpoint_again_is_harmless()
    {
        PublishDays(0, 1);
        var first = await CosignAsync();
        var second = await CosignAsync();
        JwsCompact.Parse(second.Cosignature!).PayloadBytes.ShouldBe(JwsCompact.Parse(first.Cosignature!).PayloadBytes);
    }

    [Fact]
    public async Task Split_view_gives_fork_evidence_and_the_witness_stops()
    {
        PublishDays(0, 1);
        (await CosignAsync()).Cosignature.ShouldNotBeNull();
        PublishOtherView(1);

        var result = await CosignAsync();

        result.Cosignature.ShouldBeNull();
        result.Evidence!.Seq.ShouldBe(0);
        _saved.ShouldBe([result.Evidence]);
        ForkEvidenceCheck.Check(ForkEvidence.Parse(result.Evidence.ToCanonicalJson()), _f.FintechKeys).ShouldBeNull();

        var later = await CosignAsync();
        later.Cosignature.ShouldBeNull();
        later.Detail.ShouldContain("fork was found earlier");
    }

    [Fact]
    public async Task Rewritten_history_is_found_even_when_the_log_moved_on()
    {
        PublishDays(0, 2);
        await CosignAsync();
        PublishOtherView(2);
        _f.Clock.Advance(TimeSpan.FromDays(1));
        _f.Publish(Timestamp.From(PublisherFixture.DayOne.Value.AddDays(2)), ledger: [new("cus_000001", 1)]);

        var result = await CosignAsync();
        result.Evidence!.Seq.ShouldBe(1);
        ForkEvidenceCheck.Check(result.Evidence, _f.FintechKeys).ShouldBeNull();
    }

    [Fact]
    public async Task A_crash_while_saving_evidence_does_not_lose_the_fork()
    {
        PublishDays(0, 1);
        await CosignAsync();
        PublishOtherView(1);
        using (var store = WitnessStore.Open(At("state.json"), "w1"))
        {
            var witness = new CheckpointWitness(store, _key, _f.Clock, _ => throw new IOException("disk full"));
            await Should.ThrowAsync<IOException>(() => witness.CosignAsync(new FolderPublicSource(_f.ProgramFolder), PublisherFixture.ProgramId, Cancel));
        }
        (await CosignAsync()).Evidence.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_log_that_went_backwards_is_refused_without_evidence()
    {
        PublishDays(0, 2);
        await CosignAsync();
        File.Copy(Path.Combine(_f.ProgramFolder, PublicPaths.Checkpoint(0)), Path.Combine(_f.ProgramFolder, PublicPaths.LatestCheckpoint), overwrite: true);

        var result = await CosignAsync();
        result.Cosignature.ShouldBeNull();
        result.Evidence.ShouldBeNull();
        result.Detail.ShouldContain("co-signed before");
    }

    [Fact]
    public async Task Checkpoints_not_signed_by_the_fintech_are_not_evidence()
    {
        PublishDays(0, 1);
        await CosignAsync();
        using var stranger = EcdsaSigner.Generate();
        var forged = new Checkpoint(PublisherFixture.ProgramId, 0, new string('1', 64), PublisherFixture.DayOne);
        await File.WriteAllTextAsync(Path.Combine(_f.ProgramFolder, PublicPaths.Checkpoint(0)), PobJws.Sign(JwsTypes.Checkpoint, forged.ToCanonicalJson(), stranger), Cancel);

        var result = await CosignAsync();
        result.Evidence.ShouldBeNull();
        result.Cosignature.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_checkpoint_that_does_not_match_the_log_is_refused()
    {
        PublishDays(0, 2);
        using var program = LoadedProgram.Load(_f.ConfigPath, new PemFileKeyStore());
        var wrong = new Checkpoint(PublisherFixture.ProgramId, 1, new string('1', 64), PublisherFixture.DayOne);
        await File.WriteAllTextAsync(Path.Combine(_f.ProgramFolder, PublicPaths.LatestCheckpoint), PobJws.Sign(JwsTypes.Checkpoint, wrong.ToCanonicalJson(), program.Signer), Cancel);
        (await Should.ThrowAsync<PobException>(() => CosignAsync())).Code.ShouldBe("log.checkpoint");
    }

    [Fact]
    public async Task Unlisted_witnesses_keys_and_programs_are_refused()
    {
        PublishDays(0, 1);
        using var other = EcdsaSigner.Generate();
        (await Should.ThrowAsync<PobException>(() => CosignAsync(other))).Code.ShouldBe(ErrorCodes.WitnessState);
        (await Should.ThrowAsync<PobException>(() => CosignAsync(id: "w2"))).Code.ShouldBe(ErrorCodes.WitnessState);
        (await Should.ThrowAsync<PobException>(() => CosignAsync(program: "other"))).Code.ShouldBe(ErrorCodes.WitnessState);
        File.Exists(At("state.json")).ShouldBeFalse();
    }

    [Fact]
    public async Task State_belongs_to_one_witness_and_is_locked_while_open()
    {
        PublishDays(0, 1);
        await CosignAsync();
        Should.Throw<PobException>(() => WitnessStore.Open(At("state.json"), "w2")).Code.ShouldBe(ErrorCodes.WitnessState);
        using (WitnessStore.Open(At("state.json"), "w1"))
        {
            Should.Throw<IOException>(() => WitnessStore.Open(At("state.json"), "w1"));
        }
        WitnessStore.Open(At("state.json"), "w1").Dispose();
    }

    [Fact]
    public async Task Cosignatures_of_other_checkpoints_keys_and_names_do_not_count()
    {
        PublishDays(0, 1);
        var checkpoint = SignedCheckpoint.Open(_f.Read("checkpoints", "0.jws"), PublisherFixture.ProgramId, _f.FintechKeys).Payload;
        var good = (await CosignAsync()).Cosignature!;
        using var other = EcdsaSigner.Generate();
        ProgramWitness[] listed = [new("w1", new Jwks([_key.PublicKey]))];
        string Sign(Checkpoint c, string name, ISigner signer) => PobJws.Sign(JwsTypes.Cosignature, new Cosignature(c, name).ToCanonicalJson(), signer);
        int Count(string jws, ProgramWitness[]? witnesses = null) =>
            WitnessQuorum.Count(checkpoint, witnesses ?? listed, new Dictionary<string, string> { ["w1"] = jws, ["w2"] = jws });

        Count(good).ShouldBe(1);
        Count(Sign(checkpoint with { EntryHash = new string('1', 64) }, "w1", _key)).ShouldBe(0);
        Count(Sign(checkpoint with { Seq = 1 }, "w1", _key)).ShouldBe(0);
        Count(Sign(checkpoint, "w1", other)).ShouldBe(0);
        Count(Sign(checkpoint, "w2", _key)).ShouldBe(0);
        Count("garbage").ShouldBe(0);
        Count(good, []).ShouldBe(0);
    }

    [Fact]
    public void Two_names_for_one_key_count_once()
    {
        PublishDays(0, 1);
        var checkpoint = SignedCheckpoint.Open(_f.Read("checkpoints", "0.jws"), PublisherFixture.ProgramId, _f.FintechKeys).Payload;
        var keys = new Jwks([_key.PublicKey]);
        var found = new Dictionary<string, string>();
        foreach (var name in new[] { "w1", "w2" })
        {
            found[name] = PobJws.Sign(JwsTypes.Cosignature, new Cosignature(checkpoint, name).ToCanonicalJson(), _key);
        }
        WitnessQuorum.Count(checkpoint, [new("w1", keys), new("w2", keys)], found).ShouldBe(1);
    }

    [Fact]
    public async Task A_verifier_can_trust_its_own_witnesses_instead_of_the_listed_ones()
    {
        PublishDays(0, 1);
        Save(await CosignAsync());
        using var other = EcdsaSigner.Generate();
        (await VerifyAsync(1, [new ProgramWitness("w1", new Jwks([other.PublicKey]))])).Status.ShouldBe(ReportStatus.Invalid);
    }

    [Fact]
    public void Evidence_that_proves_nothing_is_rejected()
    {
        using var program = LoadedProgram.Load(_f.ConfigPath, new PemFileKeyStore());
        using var stranger = EcdsaSigner.Generate();
        string Sign(long seq, char hash, ISigner signer, string id = "p") =>
            PobJws.Sign(JwsTypes.Checkpoint, new Checkpoint(id, seq, new string(hash, 64), PublisherFixture.DayOne).ToCanonicalJson(), signer);
        string? Check(string a, string b) => ForkEvidenceCheck.Check(new ForkEvidence("p", 4, "w1", a, b, PublisherFixture.DayOne), _f.FintechKeys);
        var first = Sign(4, 'a', program.Signer);

        Check(first, Sign(4, 'b', program.Signer)).ShouldBeNull();
        Check(first, first).ShouldNotBeNull();
        Check(first, Sign(5, 'b', program.Signer)).ShouldNotBeNull();
        Check(first, Sign(4, 'b', stranger)).ShouldNotBeNull();
        Check(first, Sign(4, 'b', program.Signer, "q")).ShouldNotBeNull();
        Check(first, PobJws.Sign(JwsTypes.Checkpoint, "{}"u8.ToArray(), program.Signer)).ShouldNotBeNull();
        Check("garbage", first).ShouldNotBeNull();
    }
}
