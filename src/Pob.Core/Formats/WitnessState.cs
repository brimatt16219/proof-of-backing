using System.Text.Json.Nodes;
using Pob.Core.Json;
using Pob.Core.Log;

namespace Pob.Core.Formats;

/// <summary>A checkpoint a witness has co-signed.</summary>
/// <param name="Seq">The sequence number.</param>
/// <param name="EntryHash">The entry hash, hex.</param>
/// <param name="Checkpoint">The signed checkpoint.</param>
public sealed record SeenCheckpoint(long Seq, string EntryHash, string Checkpoint);

/// <summary>What a witness remembers about one program.</summary>
/// <param name="ProgramId">The program id.</param>
/// <param name="Last">The last co-signed position.</param>
/// <param name="Seen">Every co-signed checkpoint, ascending. The last one is <paramref name="Last"/>.</param>
/// <param name="ForkDetected">True once conflicting checkpoints were seen. The witness then signs nothing more for the program.</param>
public sealed record WitnessedProgram(string ProgramId, LogLink Last, IReadOnlyList<SeenCheckpoint> Seen, bool ForkDetected);

/// <summary>A witness's private state file (ADR 0013).</summary>
/// <param name="WitnessId">The witness id.</param>
/// <param name="Programs">The programs, possibly none.</param>
public sealed record WitnessState(string WitnessId, IReadOnlyList<WitnessedProgram> Programs)
{
    private const int MaxPrograms = 10_000;
    private const int MaxSeen = 1_000_000;

    /// <summary>Parses the file strictly.</summary>
    public static WitnessState Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.WitnessState, r => new WitnessState(
        r.Id("witness_id"),
        ProgramFields.Unique(r, "programs", r.Objects("programs", 0, MaxPrograms, ReadProgram), p => p.ProgramId)));

    /// <summary>The canonical JSON form.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = JsonBuild.Document(FormatTypes.WitnessState);
        json["witness_id"] = WitnessId;
        json["programs"] = JsonBuild.Objects(Programs.Select(p => new JsonObject
        {
            ["program_id"] = p.ProgramId,
            ["seq"] = p.Last.Seq,
            ["entry_hash"] = p.Last.EntryHash,
            ["as_of"] = p.Last.AsOf.Text,
            ["statement_digest"] = p.Last.StatementDigest,
            ["seen"] = JsonBuild.Objects(p.Seen.Select(s => new JsonObject
            {
                ["seq"] = s.Seq,
                ["entry_hash"] = s.EntryHash,
                ["checkpoint"] = s.Checkpoint,
            })),
            ["fork_detected"] = p.ForkDetected,
        }));
        return CanonicalJson.Serialize(json);
    }

    private static WitnessedProgram ReadProgram(ObjectReader r)
    {
        var program = new WitnessedProgram(
            r.Id("program_id"),
            new LogLink(r.Integer("seq"), r.HexText("entry_hash"), r.Time("as_of"), r.HexText("statement_digest")),
            r.Objects("seen", 1, MaxSeen, s => new SeenCheckpoint(s.Integer("seq"), s.HexText("entry_hash"), s.AsJws(s.String("checkpoint"), "checkpoint"))),
            r.Boolean("fork_detected"));
        for (var i = 1; i < program.Seen.Count; i++)
        {
            if (program.Seen[i].Seq <= program.Seen[i - 1].Seq)
            {
                throw r.Fail("seen", "must be ascending");
            }
        }
        var last = program.Seen[^1];
        return last.Seq == program.Last.Seq && last.EntryHash == program.Last.EntryHash ? program : throw r.Fail("seen", "must end at the last position");
    }
}
