using System.Text.Json.Nodes;
using Pob.Core.Formats;
using Pob.Core.Json;

namespace Pob.Core.Reports;

/// <summary>The result of one check.</summary>
public enum CheckOutcome
{
    /// <summary>The check passed.</summary>
    Pass,

    /// <summary>The check passed with a warning.</summary>
    Warn,

    /// <summary>The check failed.</summary>
    Fail,

    /// <summary>The statement is onchain but not final yet. It does not change the status.</summary>
    PendingOnchain,
}

/// <summary>The overall status, with values equal to CLI exit codes.</summary>
public enum ReportStatus
{
    /// <summary>Everything passed.</summary>
    Pass = 0,

    /// <summary>At least one warning.</summary>
    Warn = 1,

    /// <summary>An economic check failed.</summary>
    Fail = 2,

    /// <summary>An integrity check failed.</summary>
    Invalid = 3,
}

/// <summary>One reported check.</summary>
/// <param name="Id">The catalog id.</param>
/// <param name="Outcome">The result.</param>
/// <param name="Detail">A short explanation, or empty.</param>
public sealed record CheckResult(string Id, CheckOutcome Outcome, string Detail);

/// <summary>A verification report (spec section 4).</summary>
public sealed record VerificationReport
{
    private static readonly string[] OutcomeNames = ["pass", "warn", "fail", "pending_onchain"];
    private static readonly string[] StatusNames = ["PASS", "WARN", "FAIL", "INVALID"];

    /// <summary>The program id, or null when it could not be read.</summary>
    public required string? ProgramId { get; init; }

    /// <summary>The cutoff, or null when it could not be read.</summary>
    public required Timestamp? AsOf { get; init; }

    /// <summary>The statement id, or null when it could not be read.</summary>
    public required string? StatementId { get; init; }

    /// <summary>The checks, in catalog order.</summary>
    public required IReadOnlyList<CheckResult> Checks { get; init; }

    /// <summary>Coverage before the cap, or null when it could not be computed.</summary>
    public required long? CoverageBpsUncapped { get; init; }

    /// <summary>The overall status.</summary>
    public required ReportStatus Status { get; init; }

    /// <summary>When the verifier ran.</summary>
    public required Timestamp VerifiedAt { get; init; }

    /// <summary>The verifier name and version.</summary>
    public required string Verifier { get; init; }

    /// <summary>Works out the status from the checks.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatSchema"/> for an unknown check or a result its kind does not allow.</exception>
    public static ReportStatus StatusOf(IEnumerable<CheckResult> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var status = ReportStatus.Pass;
        foreach (var check in checks)
        {
            var kind = CheckCatalog.Find(check.Id)?.Kind ?? throw new PobException(ErrorCodes.FormatSchema, $"Unknown check \"{check.Id}\".");
            var effect = (kind, check.Outcome) switch
            {
                (_, CheckOutcome.Pass) => ReportStatus.Pass,
                (CheckKind.Integrity, CheckOutcome.Fail) => ReportStatus.Invalid,
                (CheckKind.Economic, CheckOutcome.Fail) => ReportStatus.Fail,
                (CheckKind.Economic or CheckKind.Advisory, CheckOutcome.Warn) => ReportStatus.Warn,
                (CheckKind.Advisory, CheckOutcome.PendingOnchain) when check.Id == "chain.finality" => ReportStatus.Pass,
                _ => throw new PobException(ErrorCodes.FormatSchema, $"Check \"{check.Id}\" cannot have result {check.Outcome}."),
            };
            status = effect > status ? effect : status;
        }
        return status;
    }

    /// <summary>Parses a report strictly. The status must follow from the checks.</summary>
    public static VerificationReport Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.VerificationReport, r =>
    {
        var report = new VerificationReport
        {
            ProgramId = r.Nullable("program_id", r.Id),
            AsOf = r.Nullable("as_of", r.Time),
            StatementId = r.Nullable("statement_id", n => r.HexText(n)),
            Checks = r.Objects("checks", 1, CheckCatalog.All.Count, c => new CheckResult(
                c.String("id"),
                (CheckOutcome)Array.IndexOf(OutcomeNames, c.OneOf("result", OutcomeNames)),
                c.Text("detail", 0, 1000))),
            CoverageBpsUncapped = r.NullableInteger("coverage_bps_uncapped"),
            Status = (ReportStatus)Array.IndexOf(StatusNames, r.OneOf("status", StatusNames)),
            VerifiedAt = r.Time("verified_at"),
            Verifier = r.Text("verifier", 1, 100),
        };
        return report.Status == StatusOf(report.Checks) ? report : throw r.Fail("status", "does not follow from the checks");
    });

    /// <summary>The canonical JSON form.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = JsonBuild.Document(FormatTypes.VerificationReport);
        json["program_id"] = ProgramId;
        json["as_of"] = AsOf?.Text;
        json["statement_id"] = StatementId;
        json["checks"] = JsonBuild.Objects(Checks.Select(c => new JsonObject
        {
            ["id"] = c.Id,
            ["result"] = OutcomeNames[(int)c.Outcome],
            ["detail"] = c.Detail,
        }));
        json["coverage_bps_uncapped"] = CoverageBpsUncapped;
        json["status"] = StatusNames[(int)Status];
        json["verified_at"] = VerifiedAt.Text;
        json["verifier"] = Verifier;
        return CanonicalJson.Serialize(json);
    }
}
