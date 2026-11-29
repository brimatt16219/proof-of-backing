using System.Security.Cryptography;
using System.Text;
using Pob.Core;
using Pob.Core.Compact;
using Pob.Core.Escrow;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Reports;
using Pob.Core.Tree;
using Pob.Publisher.Tests;

namespace Pob.Verifier.Tests;

public sealed class EscrowVerifierTests : IDisposable
{
    private readonly PublisherFixture _f = new();

    public EscrowVerifierTests() => _f.Publish(PublisherFixture.DayOne);

    public void Dispose() => _f.Dispose();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string Acct(string customerRef) => Hex.Encode(TreeHash.Account(PublisherFixture.ProgramId, customerRef));

    private string FileAt(string relative) => Path.Combine(_f.ProgramFolder, relative);

    private string BundlePath(int seq = 0) => Path.Combine(_f.Folders.EscrowOut, PublisherFixture.ProgramId, $"{seq}.escrow.json");

    private EscrowBundle Bundle(int seq = 0) => EscrowBundle.Parse(File.ReadAllBytes(BundlePath(seq)));

    private Statement Published => Forger.Published(_f);

    private Task<EscrowRecovery> OpenAsync(EscrowBundle? bundle = null, ECDiffieHellman? key = null) =>
        new EscrowVerifier(new FolderPublicSource(_f.ProgramFolder), new PipeEscrowFormat())
            .OpenAsync(bundle ?? Bundle(), key ?? _f.EscrowKey, PublisherFixture.DayOne.Value.AddHours(5), Cancel);

    private async Task<CheckResult> FailsAsync(string check, EscrowBundle? bundle = null, ECDiffieHellman? key = null)
    {
        var recovery = await OpenAsync(bundle, key);
        recovery.Ledger.ShouldBeNull();
        recovery.Report.Status.ShouldBe(ReportStatus.Invalid);
        VerificationReport.Parse(recovery.Report.ToCanonicalJson()).Status.ShouldBe(ReportStatus.Invalid);
        return recovery.Report.Checks.Single(c => c.Id == check && c.Outcome == CheckOutcome.Fail);
    }

    private void Republish(Statement statement) => Forger.Republish(_f, statement);

    /// <summary>Plays a dishonest fintech: it escrows other contents and names that bundle in its signed statement.</summary>
    private EscrowBundle Forge(Func<string, string> change)
    {
        var bundle = Bundle();
        var plaintext = Encoding.UTF8.GetString(EscrowCipher.Open(bundle, _f.EscrowKey));
        var header = bundle.Header;
        var forged = EscrowCipher.Seal(header.ProgramId, header.AsOf, header.StatementDigest, Encoding.UTF8.GetBytes(change(plaintext)), _f.EscrowJwk);
        Republish(Published with { Escrow = new StatementEscrow(forged.BundleHash(), forged.Header.RecipientKid) });
        return forged;
    }

    [Fact]
    public async Task A_good_bundle_restores_the_ledger()
    {
        var recovery = await OpenAsync();
        recovery.Report.Status.ShouldBe(ReportStatus.Pass);
        recovery.Report.AsOf!.Text.ShouldBe(PublisherFixture.DayOne.Text);
        recovery.Report.StatementId.ShouldBe(Published.StatementId());
        recovery.Report.Checks.Select(c => c.Id).ShouldBe(
        [
            "statement.format", "statement.signature", "statement.compact", "log.format", "log.chain", "log.statement", "log.checkpoint",
            "escrow.bundle_hash", "escrow.decrypt", "escrow.accounts_unique", "escrow.totals", "escrow.root_match",
        ]);
        recovery.Ledger.ShouldBe(PublisherFixture.Ledger);
    }

    [Fact]
    public async Task Each_day_is_found_by_its_cutoff()
    {
        for (var day = 1; day < 4; day++)
        {
            var asOf = Timestamp.From(PublisherFixture.DayOne.Value.AddDays(day));
            _f.Clock.SetUtcNow(asOf.Value.AddHours(2));
            _f.Publish(asOf, ledger: [new("cus_000001", day)]);
        }
        (await OpenAsync()).Ledger.ShouldBe(PublisherFixture.Ledger);
        (await OpenAsync(Bundle(2))).Ledger.ShouldBe([new LedgerEntry("cus_000001", 2)]);
        (await OpenAsync(Bundle(3))).Ledger.ShouldBe([new LedgerEntry("cus_000001", 3)]);
    }

    [Fact]
    public async Task An_empty_ledger_can_be_restored()
    {
        _f.Clock.SetUtcNow(PublisherFixture.DayTwo.Value.AddHours(2));
        _f.Publish(PublisherFixture.DayTwo, ledger: []);
        (await OpenAsync(Bundle(1))).Ledger.ShouldBe([]);
    }

    [Fact]
    public async Task Balances_moved_between_customers_change_the_root()
    {
        var forged = Forge(t => t.Replace("|125000\n", "|125001\n", StringComparison.Ordinal).Replace("|310000\n", "|309999\n", StringComparison.Ordinal));
        await FailsAsync("escrow.root_match", forged);
        (await OpenAsync(forged)).Report.Checks.Single(c => c.Outcome == CheckOutcome.Fail).Id.ShouldBe("escrow.root_match");
    }

    [Fact]
    public async Task Customers_replaced_by_others_change_the_root()
    {
        await FailsAsync("escrow.root_match", Forge(t =>
            t.Replace("cus_000003", "cus_000004", StringComparison.Ordinal).Replace(Acct("cus_000003"), Acct("cus_000004"), StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_wrong_daily_secret_changes_the_root()
    {
        var secret = Hex.Encode(new PipeEscrowFormat().Read(EscrowCipher.Open(Bundle(), _f.EscrowKey)).Manifest.DailySecret.Span);
        await FailsAsync("escrow.root_match", Forge(t => t.Replace(secret, new string('1', 64), StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Missing_customers_fail()
    {
        var forged = Forge(t => t
            .Replace($"cus_000003|{Acct("cus_000003")}|310000\n", string.Empty, StringComparison.Ordinal)
            .Replace("\"record_count\":3", "\"record_count\":2", StringComparison.Ordinal)
            .Replace("\"liabilities\":\"435000\"", "\"liabilities\":\"125000\"", StringComparison.Ordinal));
        (await FailsAsync("escrow.totals", forged)).Detail.ShouldContain("statement");
        await FailsAsync("escrow.root_match", forged);
    }

    [Fact]
    public async Task Too_many_customers_for_the_tree_fail()
    {
        var more = string.Concat(Enumerable.Range(4, 5).Select(i => $"cus_00000{i}|{Acct($"cus_00000{i}")}|0\n"));
        await FailsAsync("escrow.root_match", Forge(t => t.Replace("\"record_count\":3", "\"record_count\":8", StringComparison.Ordinal) + more));
    }

    [Fact]
    public async Task Overdrawn_balances_must_add_up()
    {
        var good = await File.ReadAllBytesAsync(BundlePath(), Cancel);
        var manifestOnly = Forge(t => t.Replace("\"receivables\":\"4100\"", "\"receivables\":\"4101\"", StringComparison.Ordinal));
        (await FailsAsync("escrow.totals", manifestOnly)).Detail.ShouldContain("manifest");
        await File.WriteAllBytesAsync(BundlePath(), good, Cancel);
        var both = Forge(t => t
            .Replace("|-4100\n", "|-4101\n", StringComparison.Ordinal)
            .Replace("\"receivables\":\"4100\"", "\"receivables\":\"4101\"", StringComparison.Ordinal));
        (await FailsAsync("escrow.totals", both)).Detail.ShouldContain("statement");
    }

    [Fact]
    public async Task Manifest_totals_must_match_the_records()
    {
        var forged = Forge(t => t.Replace("\"liabilities\":\"435000\"", "\"liabilities\":\"435001\"", StringComparison.Ordinal));
        (await FailsAsync("escrow.totals", forged)).Detail.ShouldContain("manifest");
    }

    [Fact]
    public async Task Totals_that_overflow_fail()
    {
        var forged = Forge(t => t
            .Replace("|125000\n", "|4611686018427387903\n", StringComparison.Ordinal)
            .Replace("|310000\n", "|4611686018427387903\n", StringComparison.Ordinal));
        (await FailsAsync("escrow.totals", forged)).Detail.ShouldContain("more than");
    }

    [Fact]
    public async Task Repeated_customers_and_wrong_commitments_fail()
    {
        var good = await File.ReadAllBytesAsync(BundlePath(), Cancel);
        var twice = Forge(t => t.Replace("\"record_count\":3", "\"record_count\":4", StringComparison.Ordinal) + $"cus_000001|{Acct("cus_000001")}|0\n");
        (await FailsAsync("escrow.accounts_unique", twice)).Detail.ShouldContain("more than once");
        await File.WriteAllBytesAsync(BundlePath(), good, Cancel);
        var swapped = Forge(t => t.Replace(Acct("cus_000003"), Acct("cus_000009"), StringComparison.Ordinal));
        (await FailsAsync("escrow.accounts_unique", swapped)).Detail.ShouldContain("commitment");
    }

    [Theory]
    [InlineData("\"program_id\":\"acme-pay-checking\"", "\"program_id\":\"other\"")]
    [InlineData("\"as_of\":\"2026-11-23T23:59:59-05:00\"", "\"as_of\":\"2026-11-24T04:59:59+00:00\"")]
    [InlineData("\"statement_digest\":\"", "\"statement_digest\":\"0")]
    [InlineData("customer_ref|acct", "wrong|acct")]
    public async Task Wrong_manifests_and_malformed_contents_fail(string from, string to)
    {
        await FailsAsync("escrow.decrypt", Forge(t => t.Replace(from, to, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_manifest_for_another_statement_fails()
    {
        var digest = Bundle().Header.StatementDigest;
        await FailsAsync("escrow.decrypt", Forge(t => t.Replace(digest, new string('1', 64), StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_bundle_the_statement_does_not_name_fails()
    {
        var b = Bundle();
        var plaintext = EscrowCipher.Open(b, _f.EscrowKey);
        var again = EscrowCipher.Seal(b.Header.ProgramId, b.Header.AsOf, b.Header.StatementDigest, plaintext, _f.EscrowJwk);
        (await FailsAsync("escrow.bundle_hash", again)).Detail.ShouldContain("named in the statement");
        await FailsAsync("escrow.bundle_hash", b with { Ciphertext = [(byte)(b.Ciphertext[0] ^ 1), .. b.Ciphertext[1..]] });
        await FailsAsync("escrow.decrypt", b with { Ciphertext = [(byte)(b.Ciphertext[0] ^ 1), .. b.Ciphertext[1..]] });
    }

    [Fact]
    public async Task A_wrong_recipient_key_fails()
    {
        using var other = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        (await FailsAsync("escrow.decrypt", key: other)).Detail.ShouldContain("another recipient");
    }

    [Fact]
    public async Task Recipient_and_digest_must_match_the_statement()
    {
        var b = Bundle();
        Republish(Published with { Escrow = new StatementEscrow(b.BundleHash(), _f.FintechKeys.Keys[0].Thumbprint) });
        (await FailsAsync("escrow.bundle_hash")).Detail.ShouldContain("recipient");

        var plaintext = EscrowCipher.Open(b, _f.EscrowKey);
        var other = EscrowCipher.Seal(b.Header.ProgramId, b.Header.AsOf, new string('1', 64), plaintext, _f.EscrowJwk);
        Republish(Published with { Escrow = new StatementEscrow(other.BundleHash(), other.Header.RecipientKid) });
        (await FailsAsync("escrow.bundle_hash", other)).Detail.ShouldContain("digest");
    }

    [Fact]
    public async Task Cutoffs_that_were_never_published_fail()
    {
        var b = Bundle();
        foreach (var asOf in new[] { PublisherFixture.DayTwo, Timestamp.Parse("2026-11-01T23:59:59-05:00"), Timestamp.Parse("2026-11-24T04:59:59+00:00") })
        {
            (await FailsAsync("escrow.bundle_hash", b with { Header = b.Header with { AsOf = asOf } })).Detail.ShouldContain("No published statement");
        }
    }

    [Fact]
    public async Task A_bad_compact_signature_fails()
    {
        var statement = Published;
        Republish(statement with { Compact = new CompactSignature(statement.Compact.Digest, statement.Compact.S, statement.Compact.R) });
        await FailsAsync("statement.compact");
    }

    [Fact]
    public async Task Tampered_public_files_fail()
    {
        var path = FileAt(PublicPaths.Statement(0));
        var good = await File.ReadAllTextAsync(path, Cancel);
        await File.WriteAllTextAsync(path, good[..^6] + "AAAAAA", Cancel);
        await FailsAsync("statement.signature");
        File.Delete(FileAt(PublicPaths.Entry(0)));
        await FailsAsync("log.format");
        await File.WriteAllTextAsync(FileAt(PublicPaths.LatestCheckpoint), "garbage", Cancel);
        await FailsAsync("log.checkpoint");
        File.Delete(FileAt(PublicPaths.LatestCheckpoint));
        (await Should.ThrowAsync<PobException>(() => OpenAsync())).Code.ShouldBe(ErrorCodes.PublicFileMissing);
    }

    [Fact]
    public async Task Reports_hold_no_customer_data()
    {
        var forged = Forge(t => t.Replace("|125000\n", "|125001\n", StringComparison.Ordinal));
        var report = Encoding.UTF8.GetString((await OpenAsync(forged)).Report.ToCanonicalJson());
        report.ShouldNotContain("cus_");
        report.ShouldNotContain("125001");
    }

    [Fact]
    public async Task Recovery_works_when_the_bank_part_of_the_statement_is_unsound()
    {
        var published = Published;
        Republish(Forger.Resign(_f, published with { Attestations = [published.Attestations[0][..^6] + "AAAAAA"] }));
        (await OpenAsync()).Ledger.ShouldBe(PublisherFixture.Ledger);
        File.Delete(FileAt(PublicPaths.BankJwks));
        (await OpenAsync()).Ledger.ShouldBe(PublisherFixture.Ledger);
    }

    private Task<AuditResult> AuditAsync(EscrowBundle? bundle = null, Policy? local = null) =>
        new EscrowVerifier(new FolderPublicSource(_f.ProgramFolder), new PipeEscrowFormat())
            .AuditAsync(bundle ?? Bundle(), _f.EscrowKey, new VerifySettings(PublisherFixture.DayOne.Value.AddDays(90), local), Cancel);

    [Fact]
    public async Task An_audit_checks_the_ledger_and_the_statement()
    {
        var audit = await AuditAsync();
        audit.Report.Status.ShouldBe(ReportStatus.Pass);
        audit.Customers.ShouldBe(3);
        audit.Statement!.StatementId().ShouldBe(audit.Report.StatementId);
        audit.Report.Checks.Select(c => c.Id).ShouldBe(
        [
            "statement.format", "statement.signature", "statement.compact", "statement.program",
            "attestation.format", "attestation.signature", "attestation.compact", "attestation.binding", "attestation.freshness", "attestation.accounts",
            "reconcile.math", "reconcile.coverage", "reconcile.limit", "statement.timeliness",
            "log.format", "log.chain", "log.statement", "log.checkpoint",
            "escrow.bundle_hash", "escrow.decrypt", "escrow.accounts_unique", "escrow.totals", "escrow.root_match",
        ]);
        (await AuditAsync(local: new Policy(10000, 0))).Report.Checks.ShouldContain(c => c.Id == "policy.local");
    }

    [Fact]
    public async Task An_audit_fails_for_an_unsound_statement_or_ledger()
    {
        var forged = Forge(t => t.Replace("|125000\n", "|125001\n", StringComparison.Ordinal).Replace("|310000\n", "|309999\n", StringComparison.Ordinal));
        (await AuditAsync(forged)).Report.Checks.Single(c => c.Outcome == CheckOutcome.Fail).Id.ShouldBe("escrow.root_match");

        var published = Published;
        Republish(Forger.Resign(_f, published with { Attestations = [published.Attestations[0][..^6] + "AAAAAA", published.Attestations[1]] }));
        (await AuditAsync(forged)).Report.Checks.ShouldContain(c => c.Id == "attestation.signature" && c.Outcome == CheckOutcome.Fail);
        var unknown = await AuditAsync(forged with { Header = forged.Header with { AsOf = PublisherFixture.DayTwo } });
        unknown.Statement.ShouldBeNull();
        unknown.Customers.ShouldBeNull();
    }
}
