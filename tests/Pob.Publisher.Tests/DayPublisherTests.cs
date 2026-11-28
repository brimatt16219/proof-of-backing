using System.Security.Cryptography;
using System.Text;
using Pob.Core;
using Pob.Core.Attestations;
using Pob.Core.Compact;
using Pob.Core.Escrow;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;
using Pob.Core.Tree;

namespace Pob.Publisher.Tests;

public sealed class DayPublisherTests : IDisposable
{
    private readonly PublisherFixture _f = new();

    public void Dispose() => _f.Dispose();

    private static Timestamp DayOne => PublisherFixture.DayOne;

    private static Timestamp DayTwo => PublisherFixture.DayTwo;

    private Statement OpenStatement(long seq)
    {
        var result = PobJws.Verify(_f.Read("statements", $"{seq}.jws"), JwsTypes.Statement, _f.FintechKeys);
        result.IsValid.ShouldBeTrue(result.Detail);
        return Statement.Parse(result.Payload);
    }

    [Fact]
    public void One_day_produces_the_full_public_and_private_layout()
    {
        _f.Publish(DayOne);

        Directory.GetFiles(_f.ProgramFolder, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(_f.ProgramFolder, p).Replace('\\', '/')).Order(StringComparer.Ordinal)
            .ShouldBe(
            [
                "checkpoints/0.jws",
                "checkpoints/latest.jws",
                "keys/bank.jwks.json",
                "keys/fintech.jwks.json",
                "log/entries/0.json",
                "program.public.json",
                "statements/0.jws",
            ]);
        Directory.GetFiles(_f.Folders.ProofsOut, "*", SearchOption.AllDirectories).Length.ShouldBe(3);
        Directory.GetFiles(_f.Folders.EscrowOut, "*", SearchOption.AllDirectories).Length.ShouldBe(1);
    }

    [Fact]
    public void Statement_is_signed_both_ways_and_reconciles()
    {
        _f.Publish(DayOne);
        var statement = OpenStatement(0);

        statement.Compact.Check(statement.ToCompact().Preimage(), _f.FintechKeys.Keys[0]).ShouldBeNull();
        statement.Tree.RootSum.ShouldBe(new Amount(435000));
        statement.Reconciliation.AttestedCash.ShouldBe(new Amount(435000));
        statement.Reconciliation.Receivables.ShouldBe(new Amount(4100));
        statement.Reconciliation.Status.ShouldBe(StatementStatus.Pass);
        statement.PublishedAt.Text.ShouldBe("2026-11-24T01:59:59-05:00");
        foreach (var jws in statement.Attestations)
        {
            AttestationVerifier.Open(jws, Jwks.Parse(_f.Read("keys", "bank.jwks.json"))).Failure.ShouldBeNull();
        }
    }

    [Fact]
    public void Every_customer_proof_verifies_against_the_published_statement()
    {
        _f.Publish(DayOne);
        var statement = OpenStatement(0);

        foreach (var entry in PublisherFixture.Ledger)
        {
            var name = $"{Hex.Encode(TreeHash.Account(PublisherFixture.ProgramId, entry.CustomerRef))}.json";
            var proof = InclusionProof.Parse(File.ReadAllBytes(Path.Combine(_f.Folders.ProofsOut, PublisherFixture.ProgramId, "0", name)));
            proof.StatementId.ShouldBe(statement.StatementId());
            InclusionVerifier.Check(proof.Path, PublisherFixture.ProgramId, entry.CustomerRef, statement.Tree).ShouldBeNull();
        }
    }

    [Fact]
    public void Log_entry_and_checkpoint_point_at_the_statement()
    {
        _f.Publish(DayOne);
        var entry = LogEntry.Parse(Encoding.UTF8.GetBytes(_f.Read("log", "entries", "0.json")));
        var checkpoint = PobJws.Verify(_f.Read("checkpoints", "latest.jws"), JwsTypes.Checkpoint, _f.FintechKeys);

        entry.StatementId.ShouldBe(OpenStatement(0).StatementId());
        entry.PrevEntryHash.ShouldBe(LogEntry.NoPrevious);
        Checkpoint.Parse(checkpoint.Payload).EntryHash.ShouldBe(entry.EntryHash());
        _f.Read("checkpoints", "0.jws").ShouldBe(_f.Read("checkpoints", "latest.jws"));
    }

    [Fact]
    public void Escrow_opens_and_rebuilds_the_published_root()
    {
        _f.Publish(DayOne);
        var statement = OpenStatement(0);
        var bundle = EscrowBundle.Parse(File.ReadAllBytes(Path.Combine(_f.Folders.EscrowOut, PublisherFixture.ProgramId, "0.escrow.json")));
        var contents = new PipeEscrowFormat().Read(EscrowCipher.Open(bundle, _f.EscrowKey));

        bundle.BundleHash().ShouldBe(statement.Escrow.BundleHash);
        contents.Manifest.StatementDigest.ShouldBe(Hex.Encode(statement.Compact.Digest.Span));
        var tree = MerkleSumTree.Build(
            new TreeContext(PublisherFixture.ProgramId, contents.Manifest.AsOf.Text),
            contents.Manifest.DailySecret.Span,
            [.. contents.Records.Select(r => new LedgerEntry(r.CustomerRef, r.Balance))],
            statement.Tree.TreeSize);
        tree.Commitment.RootHash.ToArray().ShouldBe(statement.Tree.RootHash.ToArray());
    }

    [Fact]
    public void Public_files_hold_no_customer_data()
    {
        var day = _f.Publish(DayOne);
        var secrets = PublisherFixture.Ledger.Select(e => e.CustomerRef)
            .Concat(PublisherFixture.Ledger.Select(e => Hex.Encode(day.Tree.Prove(e.CustomerRef).Salt.Span)))
            .Concat(PublisherFixture.Ledger.Select(e => Hex.Encode(day.Tree.Prove(e.CustomerRef).Account.Span)))
            .Concat(["125000", "310000"])
            .ToArray();

        foreach (var file in Directory.GetFiles(_f.Folders.PublicOut, "*", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            if (file.EndsWith(".jws", StringComparison.Ordinal))
            {
                text = Encoding.UTF8.GetString(JwsCompact.Parse(text).PayloadBytes);
            }
            secrets.ShouldAllBe(s => !text.Contains(s, StringComparison.Ordinal), file);
        }
    }

    [Fact]
    public void Second_day_links_to_the_first()
    {
        var first = _f.Publish(DayOne);
        _f.Clock.Advance(TimeSpan.FromDays(1));
        var second = _f.Publish(DayTwo);

        second.Entry.Seq.ShouldBe(1);
        second.Entry.PrevEntryHash.ShouldBe(first.Entry.EntryHash());
        OpenStatement(1).Log.PrevStatementDigest.ShouldBe(Hex.Encode(first.Statement.Compact.Digest.Span));
        _f.Read("checkpoints", "latest.jws").ShouldBe(second.CheckpointJws);
    }

    [Fact]
    public void Same_inputs_give_the_same_tree()
    {
        var day = _f.Publish(DayOne);
        using var other = new PublisherFixture();
        other.Publish(DayOne).Tree.Commitment.RootHash.ToArray().ShouldBe(day.Tree.Commitment.RootHash.ToArray());
    }

    [Fact]
    public void A_shortfall_is_published_as_fail()
    {
        _f.Bank.SetBalance(PublisherFixture.ProgramId, "FBO-001", new Amount(300000));
        _f.Publish(DayOne).Statement.Reconciliation.Status.ShouldBe(StatementStatus.Fail);
        OpenStatement(0).Reconciliation.AdjustedCash.ShouldBe(new Amount(335000));
    }

    [Fact]
    public void Reconciling_items_are_applied_and_disclosed()
    {
        var items = new ReconcilingItemsFile(PublisherFixture.ProgramId, DayOne, [new ReconcilingItem("pending_ach_credit", true, new Amount(100), "in transit")]);
        var r = _f.Publish(DayOne, items: items).Statement.Reconciliation;
        r.AdjustedCash.ShouldBe(new Amount(435100));
        r.Items.Count.ShouldBe(1);
    }

    [Fact]
    public void Reconciling_items_for_another_day_or_program_are_refused()
    {
        Refused(ErrorCodes.PublishInput, () => _f.Publish(DayOne, items: new ReconcilingItemsFile(PublisherFixture.ProgramId, DayTwo, [])));
        Refused(ErrorCodes.PublishInput, () => _f.Publish(DayOne, items: new ReconcilingItemsFile("other", DayOne, [])));
    }

    [Fact]
    public void Attestation_problems_are_refused()
    {
        var good = _f.Bank.Attest(PublisherFixture.ProgramId, DayOne);
        Refused("attestation.accounts", () => _f.Publish(DayOne, attestations: [good[0]]));
        Refused("attestation.accounts", () => _f.Publish(DayOne, attestations: [good[0], good[0]]));
        Refused("attestation.accounts", () => _f.Publish(DayOne, attestations: [.. good, good[0]]));
        Refused("attestation.binding", () => _f.Publish(DayOne, attestations: _f.Bank.Attest("other-program", DayOne)));
        Refused("attestation.signature", () => _f.Publish(DayOne, attestations: [good[0][..^4] + "AAAA", good[1]]));
        Refused("attestation.signature", () => _f.Publish(DayOne, attestations: ["a.b.c", good[1]]));
        _f.Bank.WrongDateDays = -1;
        Refused("attestation.freshness", () => _f.Publish(DayOne));
        _f.Bank.WrongDateDays = 0;
        _f.Bank.RotateKey(EcdsaSigner.Generate());
        Refused("attestation.signature", () => _f.Publish(DayOne));
    }

    [Fact]
    public void Attestation_with_a_bad_compact_signature_is_refused()
    {
        using var bank = EcdsaSigner.Generate();
        using var other = EcdsaSigner.Generate();
        var keys = new Jwks([bank.PublicKey]);
        var draft = new AttestationDraft("example-bank", "Example Bank, N.A.", "p", "FBO-001", DayOne, "USD", new Amount(5), DayOne, "0123456789abcdef");
        var payload = BankAttestation.Parse(JwsCompact.Parse(AttestationIssuer.Issue(draft, other)).PayloadBytes).ToCanonicalJson();

        AttestationVerifier.Open(PobJws.Sign(JwsTypes.Attestation, payload, bank), keys).Failure!.CheckId.ShouldBe("attestation.compact");
        AttestationVerifier.Open(PobJws.Sign(JwsTypes.Attestation, "{}"u8.ToArray(), bank), keys).Failure!.CheckId.ShouldBe("attestation.format");
        AttestationVerifier.Open(AttestationIssuer.Issue(draft, bank), keys).Failure.ShouldBeNull();
        Should.Throw<PobException>(() => AttestationIssuer.Issue(draft with { Nonce = "x" }, bank)).Code.ShouldBe(ErrorCodes.FormatSchema);
    }

    [Fact]
    public void Non_canonical_attestation_fails_on_format()
    {
        using var bank = EcdsaSigner.Generate();
        var header = Encoding.UTF8.GetBytes($"{{\"alg\":\"ES256\",\"kid\":\"{bank.PublicKey.Kid}\",\"typ\":\"{JwsTypes.Attestation}\"}}");
        var input = $"{Base64UrlStrict.Encode(header)}.{Base64UrlStrict.Encode("{ }"u8)}";
        var jws = $"{input}.{Base64UrlStrict.Encode(bank.Sign(Encoding.ASCII.GetBytes(input)))}";

        AttestationVerifier.Open(jws, new Jwks([bank.PublicKey])).Failure!.CheckId.ShouldBe("attestation.format");
    }

    [Fact]
    public void Cutoff_in_the_future_or_out_of_order_is_refused()
    {
        var good = _f.Bank.Attest(PublisherFixture.ProgramId, DayOne);
        Refused(ErrorCodes.PublishTime, () => _f.Publish(DayTwo, attestations: good));
        _f.Publish(DayOne);
        Should.Throw<PobException>(() => _f.Publish(DayOne)).Code.ShouldBe(ErrorCodes.PublishTime);
    }

    [Fact]
    public void Ledger_errors_write_nothing()
    {
        Refused(ErrorCodes.LedgerDuplicate, () => _f.Publish(DayOne, ledger: [new("a", 1), new("a", 2)]));
        Refused(ErrorCodes.LedgerFormat, () => _f.Publish(DayOne, ledger: [new("a|b", 1)]));
    }

    [Theory]
    [InlineData("public/programs/acme-pay-checking/statements/0.jws")]
    [InlineData("public/programs/acme-pay-checking/checkpoints/0.jws")]
    [InlineData("escrow/acme-pay-checking/0.escrow.json")]
    [InlineData("proofs/acme-pay-checking/0/anything.json")]
    public void Existing_outputs_are_never_overwritten(string path)
    {
        var full = Path.Combine(_f.Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "keep");

        Should.Throw<PobException>(() => _f.Publish(DayOne)).Code.ShouldBe(ErrorCodes.PublishExists);

        File.ReadAllText(full).ShouldBe("keep");
        Path.GetFullPath(_f.AllFiles().Single()).ShouldBe(Path.GetFullPath(full));
    }

    [Fact]
    public void Changed_program_description_is_refused()
    {
        _f.Publish(DayOne);
        _f.Clock.Advance(TimeSpan.FromDays(1));
        _f.SaveConfig(_f.Config with { Policy = new Policy(1, 10000) });

        Should.Throw<PobException>(() => _f.Publish(DayTwo)).Code.ShouldBe(ErrorCodes.PublishProgramChanged);
    }

    [Fact]
    public void Rotated_bank_keys_are_added_and_old_ones_kept()
    {
        _f.Publish(DayOne);
        _f.Clock.Advance(TimeSpan.FromDays(1));
        var old = _f.Bank.Keys.Keys[0];
        _f.Bank.RotateKey(EcdsaSigner.Generate());
        _f.SaveBankKeys();
        _f.Publish(DayTwo);

        var published = Jwks.Parse(_f.Read("keys", "bank.jwks.json"));
        published.Keys.Count.ShouldBe(2);
        published.Find(old.Thumbprint).ShouldNotBeNull();
        published.Find(_f.Bank.Keys.Keys[0].Thumbprint).ShouldNotBeNull();
    }

    [Theory]
    [InlineData("seq")]
    [InlineData("prev")]
    [InlineData("statement")]
    public void Broken_log_is_refused(string change)
    {
        var day = _f.Publish(DayOne);
        _f.Clock.Advance(TimeSpan.FromDays(1));
        var bad = change switch
        {
            "seq" => day.Entry with { Seq = 5 },
            "prev" => day.Entry with { PrevEntryHash = new string('1', 64) },
            _ => day.Entry with { StatementId = new string('1', 64) },
        };
        File.WriteAllBytes(Path.Combine(_f.ProgramFolder, "log", "entries", "0.json"), bad.ToCanonicalJson());

        Should.Throw<PobException>(() => _f.Publish(DayTwo)).Code.ShouldBe(ErrorCodes.LogChain);
    }

    [Fact]
    public void Configuration_lists_witnesses_publicly()
    {
        using var witness = EcdsaSigner.Generate();
        File.WriteAllBytes(Path.Combine(_f.Root, "w1.jwks.json"), new Jwks([witness.PublicKey]).ToCanonicalJson());
        _f.SaveConfig(_f.Config with { Witnesses = [new WitnessFile("w1", "w1.jwks.json")] });
        _f.Publish(DayOne);

        ProgramPublic.Parse(Encoding.UTF8.GetBytes(_f.Read("program.public.json"))).Witnesses.Single().Jwks.Keys.Single().ShouldBe(witness.PublicKey);
    }

    [Fact]
    public void Signing_key_cannot_be_the_escrow_recipient()
    {
        File.WriteAllText(Path.Combine(_f.Root, "escrow.public.jwk.json"), _f.FintechKeys.Keys[0].ToJsonNode().ToJsonString());
        Refused(ErrorCodes.FormatJwk, () => _f.Publish(DayOne));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Should.Throw<PobException>(() => EscrowCipher.Seal("p", DayOne, new string('a', 64), [1], Jwk.FromECDsa(key))).Code.ShouldBe(ErrorCodes.FormatJwk);
    }

    private void Refused(string code, Action publish)
    {
        Should.Throw<PobException>(publish).Code.ShouldBe(code);
        _f.AllFiles().ShouldBeEmpty();
    }
}
