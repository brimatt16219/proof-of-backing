using System.Globalization;
using Pob.Core;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;

namespace Pob.Publisher;

/// <summary>
/// The static public files of one program (spec section 6).
/// </summary>
public sealed class PublicLayout
{
    private readonly string _root;

    /// <summary>Opens the layout of one program under a public output folder.</summary>
    public PublicLayout(string publicOut, string programId)
    {
        ArgumentNullException.ThrowIfNull(publicOut);
        ArgumentNullException.ThrowIfNull(programId);
        _root = Path.Combine(publicOut, "programs", programId);
    }

    /// <summary>The public program description.</summary>
    public string ProgramFile => Path.Combine(_root, "program.public.json");

    /// <summary>The fintech's keys.</summary>
    public string FintechJwks => Path.Combine(_root, "keys", "fintech.jwks.json");

    /// <summary>A mirror of the bank's keys.</summary>
    public string BankJwks => Path.Combine(_root, "keys", "bank.jwks.json");

    /// <summary>The newest checkpoint.</summary>
    public string LatestCheckpoint => Path.Combine(_root, "checkpoints", "latest.jws");

    /// <summary>A log entry.</summary>
    public string Entry(long seq) => Path.Combine(_root, "log", "entries", Name(seq, "json"));

    /// <summary>A statement.</summary>
    public string Statement(long seq) => Path.Combine(_root, "statements", Name(seq, "jws"));

    /// <summary>A checkpoint.</summary>
    public string Checkpoint(long seq) => Path.Combine(_root, "checkpoints", Name(seq, "jws"));

    /// <summary>
    /// Reads where the log stands. Every entry, its link and the last statement are checked.
    /// </summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.LogChain"/> when the files do not link together.</exception>
    public LogPosition ReadPosition()
    {
        var position = LogPosition.Start;
        LogEntry? last = null;
        while (File.Exists(Entry(position.Seq)))
        {
            last = LogEntry.Parse(File.ReadAllBytes(Entry(position.Seq)));
            if (last.Seq != position.Seq || last.PrevEntryHash != position.PrevEntryHash)
            {
                throw Broken(position.Seq);
            }
            position = position with { Seq = position.Seq + 1, PrevEntryHash = last.EntryHash(), PrevAsOf = last.AsOf };
        }
        if (last is null)
        {
            return position;
        }

        var payload = JwsCompact.Parse(File.ReadAllText(Statement(last.Seq))).PayloadBytes;
        if (Core.Formats.Statement.IdOf(payload) != last.StatementId)
        {
            throw Broken(last.Seq);
        }
        var digest = Core.Formats.Statement.Parse(payload).ToCompact().Digest();
        return position with { PrevStatementDigest = Hex.Encode(digest) };
    }

    /// <summary>Checks that a description equals the published one, if there is one.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.PublishProgramChanged"/> when it differs.</exception>
    public void CheckProgram(ProgramPublic program)
    {
        ArgumentNullException.ThrowIfNull(program);
        if (File.Exists(ProgramFile) && !File.ReadAllBytes(ProgramFile).AsSpan().SequenceEqual(program.ToCanonicalJson()))
        {
            throw new PobException(ErrorCodes.PublishProgramChanged, "The program description differs from the published one. Start a new program id instead.");
        }
    }

    /// <summary>The files of one day, in the order they must be written. The log entry comes last.</summary>
    public IReadOnlyList<(string Path, byte[] Content)> DayFiles(BuiltDay day)
    {
        ArgumentNullException.ThrowIfNull(day);
        var seq = day.Entry.Seq;
        return
        [
            (Statement(seq), System.Text.Encoding.ASCII.GetBytes(day.StatementJws)),
            (Checkpoint(seq), System.Text.Encoding.ASCII.GetBytes(day.CheckpointJws)),
            (Entry(seq), day.Entry.ToCanonicalJson()),
        ];
    }

    /// <summary>Writes the description if needed and adds any new keys. Published keys are never removed.</summary>
    public void WriteProgram(ProgramPublic program, Jwk fintechKey, Jwks bankKeys)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(bankKeys);
        if (!File.Exists(ProgramFile))
        {
            SafeFiles.Replace(ProgramFile, program.ToCanonicalJson());
        }
        MergeKeys(FintechJwks, [fintechKey]);
        MergeKeys(BankJwks, bankKeys.Keys);
    }

    private static void MergeKeys(string path, IEnumerable<Jwk> keys)
    {
        IReadOnlyList<Jwk> existing = File.Exists(path) ? Jwks.Parse(File.ReadAllText(path)).Keys : [];
        var known = existing.Select(k => k.Thumbprint).ToHashSet(StringComparer.Ordinal);
        Jwk[] added = [.. keys.Where(k => known.Add(k.Thumbprint))];
        if (added.Length > 0)
        {
            SafeFiles.Replace(path, new Jwks([.. existing, .. added]).ToCanonicalJson());
        }
    }

    private static string Name(long seq, string extension) => string.Create(CultureInfo.InvariantCulture, $"{seq}.{extension}");

    private static PobException Broken(long seq) =>
        new(ErrorCodes.LogChain, string.Create(CultureInfo.InvariantCulture, $"The published log is broken at entry {seq}."));
}
