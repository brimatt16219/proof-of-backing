using Pob.Core;
using Pob.Core.Compact;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;
using Pob.Core.Reports;
using Pob.Core.Tree;
using Pob.Publisher.Tests;

namespace Pob.Verifier.Tests;

public sealed class ProofVerifierTests : IDisposable
{
    private const string Customer = "cus_000001";

    private readonly PublisherFixture _f = new();
    private readonly EcdsaSigner _witness = EcdsaSigner.Generate();

    public void Dispose()
    {
        _witness.Dispose();
        _f.Dispose();
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private InclusionProof ProofOf(string customer = Customer, int seq = 0) => InclusionProof.Parse(File.ReadAllBytes(Path.Combine(
        _f.Folders.ProofsOut, PublisherFixture.ProgramId, $"{seq}", $"{Hex.Encode(TreeHash.Account(PublisherFixture.ProgramId, customer))}.json")));

    private Task<ProofResult> VerifyAsync(InclusionProof? proof = null, string customer = Customer, DateTimeOffset? now = null, int? quorum = null) =>
        VerifyAsync((proof ?? ProofOf()).ToCanonicalJson(), customer, now, quorum);

    private Task<ProofResult> VerifyAsync(byte[] proof, string customer, DateTimeOffset? now = null, int? quorum = null) =>
        new ProofVerifier(id => new FolderPublicSource(Path.Combine(_f.Folders.PublicOut, "programs", id))) { Quorum = quorum }
            .VerifyAsync(proof, customer, new VerifySettings(now ?? PublisherFixture.DayOne.Value.AddHours(5)), Cancel);

    private async Task FailsAsync(string check, InclusionProof proof, string customer = Customer)
    {
        var result = await VerifyAsync(proof, customer);
        result.Report.Status.ShouldBe(ReportStatus.Invalid);
        result.Balance.ShouldBeNull();
        result.BankName.ShouldBeNull();
        result.Report.Checks.Single(c => c.Outcome == CheckOutcome.Fail).Id.ShouldBe(check);
        VerificationReport.Parse(result.Report.ToCanonicalJson()).Status.ShouldBe(ReportStatus.Invalid);
    }

    private static InclusionProof With(InclusionProof p, Func<InclusionPath, InclusionPath> change) => p with { Path = change(p.Path) };

    private void PublishTwoDays()
    {
        _f.Publish(PublisherFixture.DayOne);
        _f.Clock.SetUtcNow(PublisherFixture.DayTwo.Value.AddHours(2));
        _f.Publish(PublisherFixture.DayTwo, ledger: [new(Customer, 7)]);
    }

    private void AddWitness() =>
        _f.SaveConfig(_f.Config with { Witnesses = [new WitnessFile("w1", WriteWitness())] });

    private string WriteWitness()
    {
        File.WriteAllBytes(Path.Combine(_f.Root, "w1.jwks.json"), new Jwks([_witness.PublicKey]).ToCanonicalJson());
        return "w1.jwks.json";
    }

    private void Cosign(long seq)
    {
        var latest = Checkpoint.Parse(JwsCompact.Parse(_f.Read("checkpoints", "latest.jws")).PayloadBytes);
        var path = Path.Combine(_f.ProgramFolder, PublicPaths.Cosignature(seq, "w1"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, PobJws.Sign(JwsTypes.Cosignature, new Cosignature(latest, "w1").ToCanonicalJson(), _witness));
    }

    [Fact]
    public async Task A_good_proof_passes_and_shows_the_balance()
    {
        _f.Publish(PublisherFixture.DayOne);
        var result = await VerifyAsync();
        result.Report.Status.ShouldBe(ReportStatus.Pass);
        result.Balance.ShouldBe(new Amount(125000));
        result.BankName.ShouldBe("Example Bank, N.A.");
        result.Statement!.FintechName.ShouldBe("Acme Pay");
        result.Report.StatementId.ShouldBe(result.Statement.StatementId());
        result.Report.CoverageBpsUncapped.ShouldBe(10000);
        result.Report.Checks.Select(c => c.Id).ShouldBe(
        [
            "statement.format", "statement.signature", "statement.compact", "statement.program",
            "attestation.format", "attestation.signature", "attestation.compact", "attestation.binding", "attestation.freshness", "attestation.accounts",
            "reconcile.math", "reconcile.coverage", "reconcile.limit", "statement.timeliness", "statement.staleness",
            "proof.format", "proof.statement", "proof.account", "proof.path_length", "proof.leaf_index", "proof.overflow", "proof.root_match",
            "log.format", "log.chain", "log.statement", "log.checkpoint", "log.business_days",
        ]);
    }

    [Fact]
    public async Task Overdrawn_customers_are_included_with_zero()
    {
        _f.Publish(PublisherFixture.DayOne);
        (await VerifyAsync(ProofOf("cus_000002"), "cus_000002")).Balance.ShouldBe(Amount.Zero);
    }

    [Fact]
    public async Task Older_proofs_find_their_own_statement()
    {
        PublishTwoDays();
        var now = PublisherFixture.DayTwo.Value.AddHours(5);
        (await VerifyAsync(now: now)).Balance.ShouldBe(new Amount(125000));
        (await VerifyAsync(ProofOf(seq: 1), now: now)).Balance.ShouldBe(new Amount(7));
    }

    [Fact]
    public async Task A_shortfall_still_shows_the_balance_but_fails()
    {
        _f.Publish(PublisherFixture.DayOne, ledger: [new(Customer, 500000)]);
        var result = await VerifyAsync();
        result.Report.Status.ShouldBe(ReportStatus.Fail);
        result.Balance.ShouldBe(new Amount(500000));
    }

    [Fact]
    public async Task A_tampered_proof_fails()
    {
        _f.Publish(PublisherFixture.DayOne);
        var p = ProofOf();
        await FailsAsync("proof.account", p, "cus_000003");
        await FailsAsync("proof.account", With(p, x => x with { Account = new byte[32] }));
        await FailsAsync("proof.path_length", With(p, x => x with { Path = [.. x.Path.Skip(1)] }));
        await FailsAsync("proof.leaf_index", With(p, x => x with { LeafIndex = 4 }));
        await FailsAsync("proof.root_match", With(p, x => x with { Balance = new Amount(125001) }));
        await FailsAsync("proof.root_match", With(p, x => x with { Salt = new byte[32] }));
        await FailsAsync("proof.root_match", With(p, x => x with { LeafIndex = x.LeafIndex ^ 1 }));
        await FailsAsync("proof.overflow", With(p, x => x with { Path = [x.Path[0] with { Sum = Amount.MaxValue }, .. x.Path.Skip(1)] }));
    }

    [Fact]
    public async Task A_malformed_proof_fails_without_reading_anything_else()
    {
        var result = await VerifyAsync("{}"u8.ToArray(), Customer);
        result.Report.Checks.Single().Id.ShouldBe("proof.format");
        result.Report.ProgramId.ShouldBeNull();
        result.Statement.ShouldBeNull();
        VerificationReport.Parse(result.Report.ToCanonicalJson()).Status.ShouldBe(ReportStatus.Invalid);
    }

    [Fact]
    public async Task A_proof_for_an_unpublished_statement_fails()
    {
        PublishTwoDays();
        await FailsAsync("proof.statement", ProofOf() with { StatementId = new string('1', 64) });
        await FailsAsync("proof.statement", ProofOf() with { AsOf = PublisherFixture.DayTwo });
    }

    [Fact]
    public async Task A_proof_with_another_spelling_of_the_cutoff_fails()
    {
        _f.Publish(PublisherFixture.DayOne);
        await FailsAsync("proof.statement", ProofOf() with { AsOf = Timestamp.Parse("2026-11-24T04:59:59+00:00") });
    }

    [Fact]
    public async Task A_proof_for_another_program_cannot_find_its_files()
    {
        _f.Publish(PublisherFixture.DayOne);
        (await Should.ThrowAsync<PobException>(() => VerifyAsync(ProofOf() with { ProgramId = "other" }))).Code.ShouldBe(ErrorCodes.PublicFileMissing);
    }

    [Fact]
    public async Task An_unsound_statement_fails()
    {
        _f.Publish(PublisherFixture.DayOne);
        var published = Forger.Published(_f);
        var changed = published with { Compact = new CompactSignature(published.Compact.Digest, published.Compact.S, published.Compact.R) };
        Forger.Republish(_f, changed);
        await FailsAsync("statement.compact", ProofOf() with { StatementId = changed.StatementId() });

        changed = Forger.Resign(_f, published with { Attestations = [published.Attestations[0][..^6] + "AAAAAA", published.Attestations[1]] });
        Forger.Republish(_f, changed);
        await FailsAsync("attestation.signature", ProofOf() with { StatementId = changed.StatementId() });
    }

    [Fact]
    public async Task Every_day_after_the_statement_is_checked()
    {
        for (var day = 0; day < 4; day++)
        {
            var asOf = Timestamp.From(PublisherFixture.DayOne.Value.AddDays(day));
            _f.Clock.SetUtcNow(asOf.Value.AddHours(2));
            _f.Publish(asOf);
        }
        var path = Path.Combine(_f.ProgramFolder, PublicPaths.Entry(1));
        var entry = LogEntry.Parse(await File.ReadAllBytesAsync(path, Cancel));
        await File.WriteAllBytesAsync(path, (entry with { PrevEntryHash = new string('1', 64) }).ToCanonicalJson(), Cancel);
        await FailsAsync("log.chain", ProofOf());
    }

    [Fact]
    public async Task A_changed_later_day_fails()
    {
        PublishTwoDays();
        var path = Path.Combine(_f.ProgramFolder, PublicPaths.Entry(1));
        var entry = LogEntry.Parse(await File.ReadAllBytesAsync(path, Cancel));
        await File.WriteAllBytesAsync(path, (entry with { PrevEntryHash = new string('1', 64) }).ToCanonicalJson(), Cancel);
        await FailsAsync("log.chain", ProofOf());
    }

    [Fact]
    public async Task A_listed_witness_is_needed_by_default()
    {
        AddWitness();
        _f.Publish(PublisherFixture.DayOne);
        await FailsAsync("log.witness_quorum", ProofOf());
        (await VerifyAsync(quorum: 0)).Report.Status.ShouldBe(ReportStatus.Pass);
        Cosign(0);
        var report = (await VerifyAsync()).Report;
        report.Status.ShouldBe(ReportStatus.Pass);
        report.Checks.ShouldContain(c => c.Id == "log.witness_quorum" && c.Outcome == CheckOutcome.Pass);
        (await VerifyAsync(quorum: 2)).Report.Status.ShouldBe(ReportStatus.Invalid);
    }

    [Fact]
    public async Task The_verifiers_own_witnesses_replace_the_listed_ones()
    {
        AddWitness();
        _f.Publish(PublisherFixture.DayOne);
        Cosign(0);
        using var other = EcdsaSigner.Generate();
        var verifier = new ProofVerifier(_ => new FolderPublicSource(_f.ProgramFolder)) { KnownWitnesses = [new ProgramWitness("w1", new Jwks([other.PublicKey]))] };
        var result = await verifier.VerifyAsync(ProofOf().ToCanonicalJson(), Customer, new VerifySettings(PublisherFixture.DayOne.Value.AddHours(5)), Cancel);
        result.Report.Checks.Single(c => c.Outcome == CheckOutcome.Fail).Id.ShouldBe("log.witness_quorum");
    }

    [Fact]
    public async Task The_banks_own_keys_can_replace_the_mirror()
    {
        _f.Publish(PublisherFixture.DayOne);
        using var other = EcdsaSigner.Generate();
        var verifier = new ProofVerifier(_ => new FolderPublicSource(_f.ProgramFolder)) { BankKeys = new Jwks([other.PublicKey]) };
        var result = await verifier.VerifyAsync(ProofOf().ToCanonicalJson(), Customer, new VerifySettings(PublisherFixture.DayOne.Value.AddHours(5)), Cancel);
        result.Report.Checks.Single(c => c.Outcome == CheckOutcome.Fail).Id.ShouldBe("attestation.signature");
    }

    [Fact]
    public async Task An_omitted_customer_has_no_valid_proof()
    {
        _f.Publish(PublisherFixture.DayOne);
        var forged = With(ProofOf("cus_000003"), x => x with { Account = TreeHash.Account(PublisherFixture.ProgramId, "cus_000009") });
        await FailsAsync("proof.root_match", forged, "cus_000009");
    }

    [Fact]
    public async Task Any_changed_byte_of_a_proof_fails()
    {
        _f.Publish(PublisherFixture.DayOne);
        var good = ProofOf().ToCanonicalJson();
        for (var i = 0; i < good.Length; i++)
        {
            byte[] changed = [.. good];
            changed[i] ^= 1;
            try
            {
                (await VerifyAsync(changed, Customer)).Report.Status.ShouldBe(ReportStatus.Invalid, $"byte {i}");
            }
            catch (PobException ex)
            {
                // Another program id names a folder that does not exist.
                ex.Code.ShouldBe(ErrorCodes.PublicFileMissing);
            }
        }
    }
}
