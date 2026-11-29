using System.Globalization;
using Pob.Core;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Reconciliation;
using Pob.Core.Reports;

namespace Pob.Verifier;

/// <summary>
/// Walks a program's file log: links, every statement, checkpoints, gaps and witness co-signatures (spec section 6).
/// </summary>
/// <remarks>Every statement must be sound. Coverage, limits and timeliness are reported for the newest one.</remarks>
public sealed class LogVerifier(IPublicSource files)
{
    /// <summary>The bank's keys from its own address, or null for the published mirror.</summary>
    public Jwks? BankKeys { get; init; }

    /// <summary>Checks the log from <paramref name="fromSeq"/> to the newest checkpoint.</summary>
    /// <param name="programId">The program id.</param>
    /// <param name="fromSeq">The first position. Earlier entries are taken as they are.</param>
    /// <param name="quorum">How many witnesses must have co-signed the newest checkpoint. Null means one if there are any; 0 skips the check.</param>
    /// <param name="knownWitnesses">The witnesses to trust, or null for the program's listed ones.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="PobException">When the program description or keys cannot be read.</exception>
    public async Task<VerificationReport> VerifyAsync(
        string programId,
        long fromSeq,
        int? quorum,
        IReadOnlyList<ProgramWitness>? knownWitnesses,
        VerifySettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var report = new ReportBuilder { ProgramId = programId };
        var program = await ProgramFiles.LoadAsync(files, BankKeys, cancellationToken).ConfigureAwait(false);
        if (!report.Require("statement.program", program.Program.ProgramId == programId, $"The public files are for {program.Program.ProgramId}."))
        {
            return report.Build(settings.Now, ProtocolVersion.DotnetVerifier);
        }
        try
        {
            var latest = await LogChecks.LatestAsync(files, program, cancellationToken).ConfigureAwait(false);
            var last = await LogChecks.WalkAsync(
                report,
                files,
                program,
                fromSeq,
                latest.Payload,
                day =>
                {
                    StatementVerifier.CheckCompact(report, day.Statement, day.Kid, program.FintechKeys);
                    StatementVerifier.CheckContent(report, day.Statement, program);
                },
                cancellationToken).ConfigureAwait(false);
            var asOf = last.Statement.AsOf;
            report.AsOf = asOf;
            report.StatementId = last.Statement.StatementId();
            StatementVerifier.CheckStatus(report, last.Statement, settings.LocalPolicy);
            StatementVerifier.CheckTimeliness(report, last.Statement);
            var gap = TimeRules.MissedBusinessDays(asOf.LocalDate, DateOnly.FromDateTime(settings.Now.ToOffset(asOf.Value.Offset).DateTime));
            report.Add("log.posting_gap", TimeRules.PostingGap(gap), string.Create(CultureInfo.InvariantCulture, $"{gap} business days passed without a statement."));
            await LogChecks.QuorumAsync(report, files, latest.Payload, knownWitnesses ?? program.Program.Witnesses, quorum, cancellationToken).ConfigureAwait(false);
        }
        catch (PobException ex) when (CheckCatalog.Find(ex.Code) is not null)
        {
            report.Add(ex.Code, CheckOutcome.Fail, ex.Message);
        }
        return report.Build(settings.Now, ProtocolVersion.DotnetVerifier);
    }
}
