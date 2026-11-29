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

/// <summary>File log checks shared by the verifiers.</summary>
internal static class LogChecks
{
    private static readonly string[] DayChecks =
        ["statement.format", "statement.signature", "log.format", "log.chain", "log.statement", "log.checkpoint"];

    /// <summary>Reads the newest checkpoint.</summary>
    public static Task<SignedCheckpoint> LatestAsync(IPublicSource files, ProgramFiles program, CancellationToken cancellationToken) =>
        LatestAsync(files, program.Program.ProgramId, program.FintechKeys, cancellationToken);

    /// <summary>
    /// Finds a day from the newest entry back. Cutoffs rise, so the search stops at the first one before <paramref name="asOf"/>.
    /// </summary>
    public static async Task<LogDay?> FindAsync(
        IPublicSource files,
        string programId,
        Jwks keys,
        Func<LogEntry, bool> matches,
        Timestamp asOf,
        CancellationToken cancellationToken)
    {
        var latest = await LatestAsync(files, programId, keys, cancellationToken).ConfigureAwait(false);
        var walker = new LogWalker(files, programId, keys);
        for (var seq = latest.Payload.Seq; seq >= 0; seq--)
        {
            var entry = await walker.ReadEntryAsync(seq, cancellationToken).ConfigureAwait(false);
            if (matches(entry))
            {
                return await walker.ReadDayAsync(seq, null, cancellationToken).ConfigureAwait(false);
            }
            if (entry.AsOf.Value < asOf.Value)
            {
                break;
            }
        }
        return null;
    }

    /// <summary>Records what reading a day through the walker has proven.</summary>
    public static void AddDayPasses(ReportBuilder report)
    {
        foreach (var id in DayChecks)
        {
            report.Add(id, CheckOutcome.Pass);
        }
    }

    /// <summary>Walks from a position to the newest checkpoint.</summary>
    public static async Task<LogDay> WalkAsync(
        ReportBuilder report,
        IPublicSource files,
        ProgramFiles program,
        long fromSeq,
        Checkpoint latest,
        Action<LogDay> visit,
        CancellationToken cancellationToken)
    {
        if (fromSeq > latest.Seq)
        {
            throw new PobException("log.chain", Text($"The log ends at {latest.Seq}, before the requested start {fromSeq}."));
        }
        var walker = new LogWalker(files, program.Program.ProgramId, program.FintechKeys);
        var link = fromSeq > 0 ? await walker.ReadAsync(fromSeq - 1, null, cancellationToken).ConfigureAwait(false) : null;
        LogDay? last = null;
        for (var seq = fromSeq; seq <= latest.Seq; seq++)
        {
            last = await walker.ReadDayAsync(seq, link, cancellationToken).ConfigureAwait(false);
            var missed = link is null ? 0 : TimeRules.MissedBusinessDays(link.AsOf.LocalDate, last.Link.AsOf.LocalDate);
            report.Add("log.business_days", TimeRules.LogGap(missed), Text($"{missed} business days are missing before entry {seq}."));
            visit(last);
            link = last.Link;
        }
        AddDayPasses(report);
        report.Require("log.checkpoint", link!.EntryHash == latest.EntryHash, "The newest checkpoint does not match the log.");
        return last!;
    }

    /// <summary>Counts co-signatures of the newest checkpoint. Without a given quorum, one is needed if there are any witnesses.</summary>
    public static async Task QuorumAsync(
        ReportBuilder report,
        IPublicSource files,
        Checkpoint checkpoint,
        IReadOnlyList<ProgramWitness> witnesses,
        int? quorum,
        CancellationToken cancellationToken)
    {
        var needed = quorum ?? Math.Min(1, witnesses.Count);
        if (needed == 0)
        {
            return;
        }
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var witness in witnesses)
        {
            if (await files.TryReadAsync(PublicPaths.Cosignature(checkpoint.Seq, witness.WitnessId), cancellationToken).ConfigureAwait(false) is { } file)
            {
                found[witness.WitnessId] = Encoding.ASCII.GetString(file);
            }
        }
        var count = WitnessQuorum.Count(checkpoint, witnesses, found);
        report.Require("log.witness_quorum", count >= needed, QuorumDetail(count, needed, checkpoint.Seq));
    }

    /// <summary>The detail of the quorum check.</summary>
    public static string QuorumDetail(int count, int needed, long seq) => Text($"{count} of {needed} required witnesses co-signed checkpoint {seq}.");

    private static async Task<SignedCheckpoint> LatestAsync(IPublicSource files, string programId, Jwks keys, CancellationToken cancellationToken) =>
        SignedCheckpoint.Open(
            Encoding.ASCII.GetString(await files.ReadAsync(PublicPaths.LatestCheckpoint, cancellationToken).ConfigureAwait(false)),
            programId,
            keys);

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
