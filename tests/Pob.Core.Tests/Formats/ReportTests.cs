using System.Text.Json;
using Pob.Core.Reports;

namespace Pob.Core.Tests.Formats;

public class ReportTests
{
    private static ReportStatus Status(params (string Id, CheckOutcome Outcome)[] checks) =>
        VerificationReport.StatusOf(checks.Select(c => new CheckResult(c.Id, c.Outcome, "")));

    [Fact]
    public void Catalog_ids_are_unique_and_every_check_can_be_found()
    {
        CheckCatalog.All.Select(c => c.Id).Distinct().Count().ShouldBe(CheckCatalog.All.Count);
        CheckCatalog.All.ShouldAllBe(c => CheckCatalog.Find(c.Id) == c);
        CheckCatalog.Find("no.such").ShouldBeNull();
    }

    [Fact]
    public void Catalog_matches_the_report_schema()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schemas", "verification-report.schema.json")));
        doc.RootElement.GetProperty("properties").GetProperty("checks").GetProperty("items").GetProperty("properties").GetProperty("id").GetProperty("enum")
            .EnumerateArray().Select(e => e.GetString()).ShouldBe(CheckCatalog.All.Select(c => c.Id));
    }

    [Theory]
    [InlineData(ErrorCodes.ProofAccount)]
    [InlineData(ErrorCodes.ProofPathLength)]
    [InlineData(ErrorCodes.ProofLeafIndex)]
    [InlineData(ErrorCodes.ProofOverflow)]
    [InlineData(ErrorCodes.ProofRootMatch)]
    public void Proof_error_codes_are_catalog_ids(string code)
    {
        CheckCatalog.Find(code).ShouldNotBeNull();
    }

    [Fact]
    public void Integrity_failure_is_invalid_even_when_money_also_fails()
    {
        Status(("reconcile.coverage", CheckOutcome.Fail), ("statement.signature", CheckOutcome.Fail)).ShouldBe(ReportStatus.Invalid);
    }

    [Fact]
    public void Worst_result_wins()
    {
        Status(("statement.signature", CheckOutcome.Pass)).ShouldBe(ReportStatus.Pass);
        Status(("statement.signature", CheckOutcome.Pass), ("statement.staleness", CheckOutcome.Warn)).ShouldBe(ReportStatus.Warn);
        Status(("statement.staleness", CheckOutcome.Warn), ("reconcile.coverage", CheckOutcome.Fail)).ShouldBe(ReportStatus.Fail);
        Status(("reconcile.coverage", CheckOutcome.Warn)).ShouldBe(ReportStatus.Warn);
    }

    [Fact]
    public void Waiting_for_finality_does_not_change_the_status()
    {
        Status(("chain.finality", CheckOutcome.PendingOnchain)).ShouldBe(ReportStatus.Pass);
    }

    [Theory]
    [InlineData("statement.signature", CheckOutcome.Warn)]
    [InlineData("statement.staleness", CheckOutcome.Fail)]
    [InlineData("reconcile.coverage", CheckOutcome.PendingOnchain)]
    [InlineData("statement.staleness", CheckOutcome.PendingOnchain)]
    [InlineData("no.such", CheckOutcome.Pass)]
    public void Results_a_check_cannot_have_are_rejected(string id, CheckOutcome outcome)
    {
        Should.Throw<PobException>(() => Status((id, outcome))).Code.ShouldBe(ErrorCodes.FormatSchema);
    }
}
