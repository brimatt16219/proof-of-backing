using System.Globalization;
using System.Text;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;

namespace Pob.Core.Log;

/// <summary>A verified position in a log, enough to check the next entry.</summary>
/// <param name="Seq">The sequence number.</param>
/// <param name="EntryHash">The entry hash, hex.</param>
/// <param name="AsOf">The cutoff.</param>
/// <param name="StatementDigest">The compact statement digest, hex.</param>
public sealed record LogLink(long Seq, string EntryHash, Timestamp AsOf, string StatementDigest);

/// <summary>
/// Reads and verifies log entries one at a time (spec section 6). Witnesses and verifiers share this code.
/// </summary>
public sealed class LogWalker(IPublicSource source, string programId, Jwks fintechKeys)
{
    /// <summary>Reads an entry and checks its link, its statement and its checkpoint.</summary>
    /// <param name="seq">The sequence number to read.</param>
    /// <param name="previous">The verified link before it. Null when <paramref name="seq"/> is 0, or to start in the middle.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="PobException">With a catalog check id as the code.</exception>
    public async Task<LogLink> ReadAsync(long seq, LogLink? previous, CancellationToken cancellationToken)
    {
        var entry = await ReadEntryAsync(seq, cancellationToken).ConfigureAwait(false);
        CheckLink(entry, seq, previous);
        var statement = await ReadStatementAsync(entry, cancellationToken).ConfigureAwait(false);
        if (previous is not null && statement.Log.PrevStatementDigest != previous.StatementDigest)
        {
            throw Fail("log.statement", $"Statement {seq} does not name the digest of the statement before it.");
        }
        if (seq == 0 && statement.Log.PrevStatementDigest != LogEntry.NoPrevious)
        {
            throw Fail("log.statement", $"Statement 0 must have an empty previous digest.");
        }

        var hash = entry.EntryHash();
        var file = await source.TryReadAsync(PublicPaths.Checkpoint(seq), cancellationToken).ConfigureAwait(false)
            ?? throw Fail("log.checkpoint", $"Checkpoint {seq} is missing.");
        var checkpoint = SignedCheckpoint.Open(Encoding.ASCII.GetString(file), programId, fintechKeys);
        if (checkpoint.Payload.Seq != seq || checkpoint.Payload.EntryHash != hash)
        {
            throw Fail("log.checkpoint", $"Checkpoint {seq} does not match the log entry.");
        }
        return new LogLink(seq, hash, entry.AsOf, Hex.Encode(statement.ToCompact().Digest()));
    }

    private async Task<LogEntry> ReadEntryAsync(long seq, CancellationToken cancellationToken)
    {
        var file = await source.TryReadAsync(PublicPaths.Entry(seq), cancellationToken).ConfigureAwait(false)
            ?? throw Fail("log.format", $"Log entry {seq} is missing.");
        LogEntry entry;
        try
        {
            entry = LogEntry.Parse(file);
        }
        catch (PobException ex)
        {
            throw new PobException("log.format", Text($"Log entry {seq} is malformed: {ex.Message}"), ex);
        }
        return entry.Seq == seq && entry.ProgramId == programId
            ? entry
            : throw Fail("log.format", $"Log entry {seq} is for another program or position.");
    }

    private static void CheckLink(LogEntry entry, long seq, LogLink? previous)
    {
        if (seq == 0 && entry.PrevEntryHash != LogEntry.NoPrevious)
        {
            throw Fail("log.chain", $"Log entry 0 must have an empty previous hash.");
        }
        if (previous is null)
        {
            return;
        }
        if (previous.Seq != seq - 1 || entry.PrevEntryHash != previous.EntryHash)
        {
            throw Fail("log.chain", $"Log entry {seq} does not link to the one before it.");
        }
        if (entry.AsOf.Value <= previous.AsOf.Value)
        {
            throw Fail("log.chain", $"The cutoff of log entry {seq} is not after the one before it.");
        }
    }

    private async Task<Statement> ReadStatementAsync(LogEntry entry, CancellationToken cancellationToken)
    {
        var file = await source.TryReadAsync(PublicPaths.Statement(entry.Seq), cancellationToken).ConfigureAwait(false)
            ?? throw Fail("log.statement", $"Statement {entry.Seq} is missing.");
        var jws = PobJws.Verify(Encoding.ASCII.GetString(file), JwsTypes.Statement, fintechKeys);
        if (!jws.IsValid)
        {
            throw Fail(jws.FailureCode == ErrorCodes.FormatCanonical ? "statement.format" : "statement.signature", $"Statement {entry.Seq}: {jws.Detail}");
        }
        Statement statement;
        try
        {
            statement = Statement.Parse(jws.Payload);
            _ = statement.ToCompact();
        }
        catch (PobException ex)
        {
            throw new PobException("statement.format", Text($"Statement {entry.Seq}: {ex.Message}"), ex);
        }
        var matches = Statement.IdOf(jws.Payload) == entry.StatementId
            && statement.ProgramId == entry.ProgramId
            && statement.AsOf.Text == entry.AsOf.Text
            && statement.Log.Seq == entry.Seq
            && statement.Log.PrevEntryHash == entry.PrevEntryHash;
        return matches ? statement : throw Fail("log.statement", $"Statement {entry.Seq} is not the one in the log entry.");
    }

    private static PobException Fail(string id, FormattableString detail) => new(id, Text(detail));

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
