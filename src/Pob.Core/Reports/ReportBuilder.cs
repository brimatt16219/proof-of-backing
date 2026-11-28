using Pob.Core.Formats;

namespace Pob.Core.Reports;

/// <summary>Collects check results. Each check appears once, with its worst result.</summary>
public sealed class ReportBuilder
{
    private readonly Dictionary<string, CheckResult> _results = new(StringComparer.Ordinal);

    /// <summary>The program id, when known.</summary>
    public string? ProgramId { get; set; }

    /// <summary>The cutoff, when known.</summary>
    public Timestamp? AsOf { get; set; }

    /// <summary>The statement id, when known.</summary>
    public string? StatementId { get; set; }

    /// <summary>Uncapped coverage, when known.</summary>
    public long? CoverageBpsUncapped { get; set; }

    /// <summary>Records a result. A worse result replaces a better one; the first of equal results stays.</summary>
    public void Add(string id, CheckOutcome outcome, string detail = "")
    {
        if (!_results.TryGetValue(id, out var existing) || Severity(outcome) > Severity(existing.Outcome))
        {
            _results[id] = new CheckResult(id, outcome, outcome == CheckOutcome.Pass ? string.Empty : detail);
        }
    }

    /// <summary>Records a pass, or a failure with its detail.</summary>
    public bool Require(string id, bool passed, string detail)
    {
        Add(id, passed ? CheckOutcome.Pass : CheckOutcome.Fail, detail);
        return passed;
    }

    /// <summary>Builds the report, with checks in catalog order.</summary>
    public VerificationReport Build(DateTimeOffset now, string verifier)
    {
        CheckResult[] checks = [.. CheckCatalog.All.Where(c => _results.ContainsKey(c.Id)).Select(c => _results[c.Id])];
        return checks.Length == _results.Count
            ? new VerificationReport
            {
                ProgramId = ProgramId,
                AsOf = AsOf,
                StatementId = StatementId,
                Checks = checks,
                CoverageBpsUncapped = CoverageBpsUncapped,
                Status = VerificationReport.StatusOf(checks),
                VerifiedAt = Timestamp.From(now),
                Verifier = verifier,
            }
            : throw new PobException(ErrorCodes.FormatSchema, "A reported check is not in the catalog.");
    }

    private static int Severity(CheckOutcome outcome) => outcome switch
    {
        CheckOutcome.Pass => 0,
        CheckOutcome.PendingOnchain => 1,
        CheckOutcome.Warn => 2,
        _ => 3,
    };
}
