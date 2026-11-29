using System.Text;
using Pob.Core;
using Pob.Core.Attestations;
using Pob.Core.Compact;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;
using Pob.Core.Reports;
using Pob.Publisher.Tests;

namespace Pob.Verifier.Tests;

public sealed class StatementVerifierTests : IDisposable
{
    private static readonly DateTimeOffset Now = PublisherFixture.DayOne.Value.AddHours(5);

    private readonly PublisherFixture _f = new();

    public void Dispose() => _f.Dispose();

    private static ReconcilingItemsFile Items(params ReconcilingItem[] items) => new(PublisherFixture.ProgramId, PublisherFixture.DayOne, items);

    private void Publish(long balance = 310000, ReconcilingItemsFile? items = null) =>
        _f.Publish(PublisherFixture.DayOne, ledger: [new("cus_000001", 125000), new("cus_000002", -4100), new("cus_000003", balance)], items: items);

    private VerificationReport Verify(string? jws = null, DateTimeOffset? now = null, Policy? local = null)
    {
        var files = new ProgramFiles(
            ProgramPublic.Parse(Encoding.UTF8.GetBytes(_f.Read("program.public.json"))),
            Jwks.Parse(_f.Read("keys", "fintech.jwks.json")),
            Jwks.Parse(_f.Read("keys", "bank.jwks.json")));
        var report = StatementVerifier.Verify(jws ?? _f.Read("statements", "0.jws"), files, new VerifySettings(now ?? Now, local));
        VerificationReport.Parse(report.ToCanonicalJson()).Status.ShouldBe(report.Status);
        return report;
    }

    /// <summary>Signs a changed statement, with a fresh compact signature, and expects exactly one failed check.</summary>
    private string FailsWith(string check, Func<Statement, Statement> change)
    {
        var report = Verify(Forger.Sign(_f, Forger.Resign(_f, change(Forger.Published(_f)))));
        report.Status.ShouldBe(ReportStatus.Invalid);
        var failed = report.Checks.Single(c => c.Outcome == CheckOutcome.Fail);
        failed.Id.ShouldBe(check);
        return failed.Detail;
    }

    private string FailsWithAttestations(string check, params string[] attestations) => FailsWith(check, s => s with { Attestations = attestations });

    private static CheckResult Check(VerificationReport report, string id) => report.Checks.Single(c => c.Id == id);

    private static string Issue(ISigner signer, string account = "FBO-001", string bank = "example-bank", string currency = "USD", string program = PublisherFixture.ProgramId) =>
        AttestationIssuer.Issue(
            new AttestationDraft(bank, "Example Bank, N.A.", program, account, PublisherFixture.DayOne, currency, new Amount(account == "FBO-002" ? 35000UL : 400000UL), PublisherFixture.DayOne, "0011223344556677"),
            signer);

    [Fact]
    public void A_good_statement_passes()
    {
        Publish();
        var report = Verify();
        report.Status.ShouldBe(ReportStatus.Pass);
        report.ProgramId.ShouldBe(PublisherFixture.ProgramId);
        report.AsOf!.Text.ShouldBe(PublisherFixture.DayOne.Text);
        report.StatementId.ShouldBe(Forger.Published(_f).StatementId());
        report.CoverageBpsUncapped.ShouldBe(10000);
        report.Checks.Select(c => c.Id).ShouldBe(
        [
            "statement.format", "statement.signature", "statement.compact", "statement.program",
            "attestation.format", "attestation.signature", "attestation.compact", "attestation.binding", "attestation.freshness", "attestation.accounts",
            "reconcile.math", "reconcile.coverage", "reconcile.limit", "statement.timeliness", "statement.staleness",
        ]);
    }

    [Fact]
    public void Bad_signatures_and_payloads_fail()
    {
        Publish();
        var good = _f.Read("statements", "0.jws");
        Verify(good[..^6] + "AAAAAA").Checks.Single().Id.ShouldBe("statement.signature");
        var garbage = Verify("garbage");
        garbage.Checks.Single().Id.ShouldBe("statement.signature");
        garbage.ProgramId.ShouldBeNull();
        using var program = Pob.Publisher.LoadedProgram.Load(_f.ConfigPath, new PemFileKeyStore());
        Check(Verify(PobJws.Sign(JwsTypes.Statement, "{}"u8.ToArray(), program.Signer)), "statement.format").Outcome.ShouldBe(CheckOutcome.Fail);
        var header = Encoding.UTF8.GetBytes($"{{\"alg\":\"ES256\",\"kid\":\"{program.Signer.PublicKey.Kid}\",\"typ\":\"{JwsTypes.Statement}\"}}");
        var input = $"{Base64UrlStrict.Encode(header)}.{Base64UrlStrict.Encode("{ }"u8)}";
        var jws = $"{input}.{Base64UrlStrict.Encode(program.Signer.Sign(Encoding.ASCII.GetBytes(input)))}";
        Verify(jws).Checks.Single().Id.ShouldBe("statement.format");
    }

    [Fact]
    public void Item_totals_that_overflow_are_invalid()
    {
        Publish();
        var huge = new ReconcilingItem("other", true, Amount.MaxValue, "x");
        var statement = Forger.Published(_f);
        var jws = Forger.Sign(_f, statement with { Reconciliation = statement.Reconciliation with { Items = [huge, huge] } });
        Check(Verify(jws), "statement.format").Outcome.ShouldBe(CheckOutcome.Fail);
    }

    [Fact]
    public void Compact_digest_and_signature_must_match()
    {
        Publish();
        var s = Forger.Published(_f);
        Check(Verify(Forger.Sign(_f, s with { Compact = new CompactSignature(s.Compact.Digest, s.Compact.S, s.Compact.R) })), "statement.compact")
            .Outcome.ShouldBe(CheckOutcome.Fail);
        Check(Verify(Forger.Sign(_f, s with { Log = s.Log with { Seq = 1 } })), "statement.compact").Detail.ShouldContain("compact.digest");
    }

    [Fact]
    public void Statement_must_match_the_program()
    {
        Publish();
        FailsWith("statement.program", s => s with { FintechName = "Other Pay" });
        FailsWith("statement.program", s => s with { FintechId = "other-pay" });
        FailsWith("statement.program", s => s with { Reconciliation = s.Reconciliation with { Policy = new Policy(1, 50) } });
        var other = Verify(Forger.Sign(_f, Forger.Resign(_f, Forger.Published(_f) with { ProgramId = "other" })));
        Check(other, "statement.program").Outcome.ShouldBe(CheckOutcome.Fail);
        var euro = Verify(Forger.Sign(_f, Forger.Resign(_f, Forger.Published(_f) with { Currency = "EUR" })));
        Check(euro, "statement.program").Outcome.ShouldBe(CheckOutcome.Fail);
        Check(euro, "attestation.binding").Outcome.ShouldBe(CheckOutcome.Fail);
    }

    [Fact]
    public void Attestations_must_be_signed_by_the_bank()
    {
        Publish();
        var good = Forger.Published(_f).Attestations;
        using var stranger = EcdsaSigner.Generate();
        FailsWithAttestations("attestation.signature", Issue(stranger), good[1]).ShouldStartWith("Statement 0: ");
        FailsWithAttestations("attestation.signature", good[0][..^6] + "AAAAAA", good[1]);
        FailsWithAttestations("attestation.format", PobJws.Sign(JwsTypes.Attestation, "{}"u8.ToArray(), _f.BankSigner), good[1]);

        var a = BankAttestation.Parse(JwsCompact.Parse(good[0]).PayloadBytes) with { LedgerBalance = new Amount(400001) };
        FailsWithAttestations("attestation.compact", PobJws.Sign(JwsTypes.Attestation, a.ToCanonicalJson(), _f.BankSigner), good[1]);
    }

    [Fact]
    public void Attestations_must_belong_to_the_statement()
    {
        Publish();
        var good = Forger.Published(_f).Attestations;
        FailsWithAttestations("attestation.binding", good[0], Issue(_f.BankSigner, "FBO-002", program: "other-program"));
        FailsWithAttestations("attestation.binding", good[0], Issue(_f.BankSigner, "FBO-002", bank: "other-bank"));
        FailsWithAttestations("attestation.binding", good[0], Issue(_f.BankSigner, "FBO-002", currency: "EUR"));
        _f.Bank.WrongDateDays = -1;
        FailsWithAttestations("attestation.freshness", [.. _f.Bank.Attest(PublisherFixture.ProgramId, PublisherFixture.DayOne)]);
    }

    [Fact]
    public void Attestations_must_cover_each_account_once()
    {
        Publish();
        var good = Forger.Published(_f).Attestations;
        // The math no longer adds up either, so look only at the account check.
        foreach (var set in new[] { new[] { good[0] }, [good[0], good[0]], [good[0], Issue(_f.BankSigner, "FBO-003")] })
        {
            var report = Verify(Forger.Sign(_f, Forger.Resign(_f, Forger.Published(_f) with { Attestations = set })));
            Check(report, "attestation.accounts").Outcome.ShouldBe(CheckOutcome.Fail);
            report.Checks.ShouldNotContain(c => c.Id == "attestation.binding");
        }
    }

    [Fact]
    public void Stored_numbers_must_equal_the_recomputed_ones()
    {
        Publish(balance: 400000);
        Verify().Status.ShouldBe(ReportStatus.Fail);
        FailsWith("reconcile.math", s => s with { Reconciliation = s.Reconciliation with { CoverageBps = 10000 } });
        FailsWith("reconcile.math", s => s with { Reconciliation = s.Reconciliation with { Status = StatementStatus.Pass } });
        FailsWith("reconcile.math", s => s with { Reconciliation = s.Reconciliation with { AttestedCash = new Amount(525000) } });
        FailsWith("reconcile.math", s => s with { Reconciliation = s.Reconciliation with { Liabilities = new Amount(1) } });
        FailsWith("reconcile.math", s => s with { Tree = s.Tree with { RootSum = new Amount(1) } });
        Verify(Forger.Sign(_f, Forger.Resign(_f, Forger.Published(_f) with { Tree = Forger.Published(_f).Tree with { RootSum = new Amount(1) } }))).CoverageBpsUncapped.ShouldBeNull();
    }

    [Fact]
    public void Adjusted_cash_below_zero_is_invalid()
    {
        Publish();
        FailsWith("reconcile.math", s => s with { Reconciliation = s.Reconciliation with { Items = [new ReconcilingItem("other", false, new Amount(435001), "x")] } })
            .ShouldContain("out of range");
    }

    [Theory]
    [InlineData(310043, ReportStatus.Warn, CheckOutcome.Warn, "43")]
    [InlineData(310435, ReportStatus.Warn, CheckOutcome.Warn, "435")]
    [InlineData(310436, ReportStatus.Fail, CheckOutcome.Fail, "436")]
    public void Coverage_follows_the_floor(long balance, ReportStatus status, CheckOutcome outcome, string shortfall)
    {
        Publish(balance);
        var report = Verify();
        report.Status.ShouldBe(status);
        Check(report, "reconcile.coverage").Outcome.ShouldBe(outcome);
        Check(report, "reconcile.coverage").Detail.ShouldEndWith($"The shortfall is {shortfall}.");
    }

    [Fact]
    public void Large_items_warn()
    {
        Publish(balance: 320000, items: Items(new ReconcilingItem("pending_ach_credit", true, new Amount(10000), "x")));
        var report = Verify();
        report.Status.ShouldBe(ReportStatus.Warn);
        Check(report, "reconcile.coverage").Outcome.ShouldBe(CheckOutcome.Pass);
        Check(report, "reconcile.limit").Detail.ShouldContain("224 basis points");
    }

    [Fact]
    public void Uncapped_coverage_is_reported()
    {
        Publish(balance: 0);
        Verify().CoverageBpsUncapped.ShouldBe(34800);
    }

    [Fact]
    public void A_stricter_local_policy_applies_and_a_looser_one_does_not()
    {
        Publish(310043, Items(new ReconcilingItem("other", true, new Amount(43), "x"), new ReconcilingItem("other", false, new Amount(43), "y")));
        Check(Verify(local: new Policy(0, 10000)), "policy.local").Outcome.ShouldBe(CheckOutcome.Warn);
        Check(Verify(local: new Policy(10000, 50)), "policy.local").Outcome.ShouldBe(CheckOutcome.Fail);
        Verify(local: new Policy(10000, 50)).Status.ShouldBe(ReportStatus.Fail);
        Verify().Checks.ShouldNotContain(c => c.Id == "policy.local");
    }

    [Fact]
    public void A_local_item_limit_can_warn()
    {
        Publish(310043, Items(new ReconcilingItem("other", true, new Amount(43), "x")));
        Verify().Status.ShouldBe(ReportStatus.Pass);
        Check(Verify(local: new Policy(0, 10000)), "policy.local").Outcome.ShouldBe(CheckOutcome.Pass);
        Check(Verify(local: new Policy(0, 0)), "policy.local").Outcome.ShouldBe(CheckOutcome.Pass);
    }

    [Fact]
    public void Local_item_limits_are_strict()
    {
        Publish(312175, Items(new ReconcilingItem("other", true, new Amount(2175), "x")));
        Verify().Status.ShouldBe(ReportStatus.Pass);
        Check(Verify(local: new Policy(0, 10)), "policy.local").Detail.ShouldContain("WARN with a floor of 9990 and an item limit of 10");
    }

    [Fact]
    public void Late_stale_and_future_statements_warn()
    {
        _f.Clock.SetUtcNow(PublisherFixture.DayOne.Value.AddHours(37));
        Publish();
        Check(Verify(now: PublisherFixture.DayOne.Value.AddHours(72)), "statement.staleness").Outcome.ShouldBe(CheckOutcome.Pass);
        var report = Verify(now: PublisherFixture.DayOne.Value.AddHours(72).AddSeconds(1));
        report.Status.ShouldBe(ReportStatus.Warn);
        Check(report, "statement.timeliness").Outcome.ShouldBe(CheckOutcome.Warn);
        Check(report, "statement.staleness").Detail.ShouldContain("72 hours");
        Check(Verify(now: PublisherFixture.DayOne.Value.AddSeconds(-1)), "statement.staleness").Detail.ShouldContain("future");
    }

    [Fact]
    public async Task Program_files_must_exist()
    {
        Publish();
        File.Delete(Path.Combine(_f.ProgramFolder, PublicPaths.BankJwks));
        var source = new FolderPublicSource(_f.ProgramFolder);
        (await Should.ThrowAsync<PobException>(() => ProgramFiles.LoadAsync(source, null, TestContext.Current.CancellationToken))).Code.ShouldBe(ErrorCodes.PublicFileMissing);
        (await ProgramFiles.LoadAsync(source, _f.Bank.Keys, TestContext.Current.CancellationToken)).BankKeys.Keys.ShouldBe(_f.Bank.Keys.Keys);
    }
}
