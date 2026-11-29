using System.Globalization;
using System.Text;
using Pob.Core;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Log;
using Pob.Core.Reconciliation;
using Pob.Core.Reports;

namespace Pob.Verifier;

/// <summary>
/// Walks a program's file log: links, statements, checkpoints, gaps and witness co-signatures (spec section 6).
/// </summary>
public sealed class LogVerifier(IPublicSource files)
{
    /// <summary>Checks the log from <paramref name="fromSeq"/> to the newest checkpoint.</summary>
    /// <param name="programId">The program id.</param>
    /// <param name="fromSeq">The first position. Earlier entries are taken as they are.</param>
    /// <param name="quorum">How many witnesses must have co-signed the newest checkpoint. 0 skips the check.</param>
    /// <param name="knownWitnesses">The witnesses to trust, or null for the program's listed ones.</param>
    /// <param name="now">The time of the check.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public async Task<VerificationReport> VerifyAsync(
        string programId,
        long fromSeq,
        int quorum,
        IReadOnlyList<ProgramWitness>? knownWitnesses,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var report = new ReportBuilder { ProgramId = programId };
        var program = ProgramPublic.Parse(await files.ReadAsync(PublicPaths.Program, cancellationToken).ConfigureAwait(false));
        if (!report.Require("statement.program", program.ProgramId == programId, $"The public files are for {program.ProgramId}."))
        {
            return report.Build(now, ProtocolVersion.DotnetVerifier);
        }
        try
        {
            var keys = Jwks.Parse(Encoding.UTF8.GetString(await files.ReadAsync(PublicPaths.FintechJwks, cancellationToken).ConfigureAwait(false)));
            var latest = SignedCheckpoint.Open(
                Encoding.ASCII.GetString(await files.ReadAsync(PublicPaths.LatestCheckpoint, cancellationToken).ConfigureAwait(false)),
                programId,
                keys);
            var last = await WalkAsync(report, programId, keys, fromSeq, latest.Payload, cancellationToken).ConfigureAwait(false);
            report.AsOf = last.AsOf;
            var gap = TimeRules.MissedBusinessDays(last.AsOf.LocalDate, DateOnly.FromDateTime(now.ToOffset(last.AsOf.Value.Offset).DateTime));
            report.Add("log.posting_gap", TimeRules.PostingGap(gap), Text($"{gap} business days passed without a statement."));
            if (quorum > 0)
            {
                var count = await CountAsync(latest.Payload, knownWitnesses ?? program.Witnesses, cancellationToken).ConfigureAwait(false);
                report.Require("log.witness_quorum", count >= quorum, Text($"{count} of {quorum} required witnesses co-signed checkpoint {latest.Payload.Seq}."));
            }
        }
        catch (PobException ex) when (CheckCatalog.Find(ex.Code) is not null)
        {
            report.Add(ex.Code, CheckOutcome.Fail, ex.Message);
        }
        return report.Build(now, ProtocolVersion.DotnetVerifier);
    }

    private async Task<LogLink> WalkAsync(ReportBuilder report, string programId, Jwks keys, long fromSeq, Checkpoint latest, CancellationToken cancellationToken)
    {
        if (fromSeq > latest.Seq)
        {
            throw new PobException("log.chain", Text($"The log ends at {latest.Seq}, before the requested start {fromSeq}."));
        }
        var walker = new LogWalker(files, programId, keys);
        var link = fromSeq > 0 ? await walker.ReadAsync(fromSeq - 1, null, cancellationToken).ConfigureAwait(false) : null;
        for (var seq = fromSeq; seq <= latest.Seq; seq++)
        {
            var next = await walker.ReadAsync(seq, link, cancellationToken).ConfigureAwait(false);
            var missed = link is null ? 0 : TimeRules.MissedBusinessDays(link.AsOf.LocalDate, next.AsOf.LocalDate);
            report.Add("log.business_days", TimeRules.LogGap(missed), Text($"{missed} business days are missing before entry {seq}."));
            link = next;
        }
        foreach (var id in new[] { "log.format", "log.chain", "log.statement", "statement.format", "statement.signature" })
        {
            report.Add(id, CheckOutcome.Pass);
        }
        report.Require("log.checkpoint", link!.EntryHash == latest.EntryHash, "The newest checkpoint does not match the log.");
        return link;
    }

    private async Task<int> CountAsync(Checkpoint checkpoint, IReadOnlyList<ProgramWitness> witnesses, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var witness in witnesses)
        {
            if (await files.TryReadAsync(PublicPaths.Cosignature(checkpoint.Seq, witness.WitnessId), cancellationToken).ConfigureAwait(false) is { } file)
            {
                found[witness.WitnessId] = Encoding.ASCII.GetString(file);
            }
        }
        return WitnessQuorum.Count(checkpoint, witnesses, found);
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
