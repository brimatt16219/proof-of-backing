using Pob.Core.Crypto;
using Pob.Core.Json;

namespace Pob.Core.Formats;

/// <summary>One entry in a program's statement log (spec section 6).</summary>
/// <param name="ProgramId">The program id.</param>
/// <param name="Seq">The sequence number, from 0.</param>
/// <param name="AsOf">The cutoff.</param>
/// <param name="StatementId">The statement id, hex.</param>
/// <param name="PrevEntryHash">The previous entry's hash, hex, or 64 zeros.</param>
public sealed record LogEntry(string ProgramId, long Seq, Timestamp AsOf, string StatementId, string PrevEntryHash)
{
    /// <summary>The previous hash of the first entry: 64 zeros.</summary>
    public const string NoPrevious = "0000000000000000000000000000000000000000000000000000000000000000";

    /// <summary>Parses the entry strictly.</summary>
    public static LogEntry Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.LogEntry, r =>
        new LogEntry(r.Id("program_id"), r.Integer("seq"), r.Time("as_of"), r.HexText("statement_id"), r.HexText("prev_entry_hash")));

    /// <summary>The entry hash, hex.</summary>
    public string EntryHash() => Hex.Encode(CryptoPrimitives.Sha256(ToCanonicalJson()));

    /// <summary>The canonical JSON form.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = JsonBuild.Document(FormatTypes.LogEntry);
        json["program_id"] = ProgramId;
        json["seq"] = Seq;
        json["as_of"] = AsOf.Text;
        json["statement_id"] = StatementId;
        json["prev_entry_hash"] = PrevEntryHash;
        return CanonicalJson.Serialize(json);
    }
}

/// <summary>The payload of a log checkpoint, signed by the fintech.</summary>
/// <param name="ProgramId">The program id.</param>
/// <param name="Seq">The sequence number of the latest entry.</param>
/// <param name="EntryHash">The hash of the latest entry, hex.</param>
/// <param name="CreatedAt">When the checkpoint was made.</param>
public sealed record Checkpoint(string ProgramId, long Seq, string EntryHash, Timestamp CreatedAt)
{
    /// <summary>Parses the payload strictly.</summary>
    public static Checkpoint Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.Checkpoint, r =>
        new Checkpoint(r.Id("program_id"), r.Integer("seq"), r.HexText("entry_hash"), r.Time("created_at")));

    /// <summary>The canonical JSON payload.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = JsonBuild.Document(FormatTypes.Checkpoint);
        json["program_id"] = ProgramId;
        json["seq"] = Seq;
        json["entry_hash"] = EntryHash;
        json["created_at"] = CreatedAt.Text;
        return CanonicalJson.Serialize(json);
    }
}

/// <summary>The payload of a witness co-signature: the checkpoint fields plus the witness id.</summary>
/// <param name="Checkpoint">The co-signed checkpoint.</param>
/// <param name="WitnessId">The witness id.</param>
public sealed record Cosignature(Checkpoint Checkpoint, string WitnessId)
{
    /// <summary>Parses the payload strictly.</summary>
    public static Cosignature Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.Cosignature, r =>
        new Cosignature(
            new Checkpoint(r.Id("program_id"), r.Integer("seq"), r.HexText("entry_hash"), r.Time("created_at")),
            r.Id("witness_id")));

    /// <summary>The canonical JSON payload.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = JsonBuild.Document(FormatTypes.Cosignature);
        json["program_id"] = Checkpoint.ProgramId;
        json["seq"] = Checkpoint.Seq;
        json["entry_hash"] = Checkpoint.EntryHash;
        json["created_at"] = Checkpoint.CreatedAt.Text;
        json["witness_id"] = WitnessId;
        return CanonicalJson.Serialize(json);
    }
}

/// <summary>Two conflicting signed checkpoints for one sequence number.</summary>
/// <param name="ProgramId">The program id.</param>
/// <param name="Seq">The sequence number.</param>
/// <param name="WitnessId">The witness that saw both.</param>
/// <param name="FirstCheckpoint">The checkpoint seen first, as a JWS.</param>
/// <param name="SecondCheckpoint">The conflicting checkpoint, as a JWS.</param>
/// <param name="DetectedAt">When the conflict was found.</param>
public sealed record ForkEvidence(string ProgramId, long Seq, string WitnessId, string FirstCheckpoint, string SecondCheckpoint, Timestamp DetectedAt)
{
    /// <summary>Parses the file strictly.</summary>
    public static ForkEvidence Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.ForkEvidence, r =>
        new ForkEvidence(
            r.Id("program_id"),
            r.Integer("seq"),
            r.Id("witness_id"),
            r.AsJws(r.String("first_checkpoint"), "first_checkpoint"),
            r.AsJws(r.String("second_checkpoint"), "second_checkpoint"),
            r.Time("detected_at")));

    /// <summary>The canonical JSON form.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = JsonBuild.Document(FormatTypes.ForkEvidence);
        json["program_id"] = ProgramId;
        json["seq"] = Seq;
        json["witness_id"] = WitnessId;
        json["first_checkpoint"] = FirstCheckpoint;
        json["second_checkpoint"] = SecondCheckpoint;
        json["detected_at"] = DetectedAt.Text;
        return CanonicalJson.Serialize(json);
    }
}
