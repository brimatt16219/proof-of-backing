using System.Numerics;
using System.Text.Json.Nodes;
using Pob.Core.Json;
using Pob.Core.Tree;

namespace Pob.Core.Formats;

/// <summary>An inclusion proof file, private to one customer (spec section 4).</summary>
/// <param name="ProgramId">The program id.</param>
/// <param name="AsOf">The cutoff.</param>
/// <param name="StatementId">The statement the proof belongs to, hex.</param>
/// <param name="Path">The tree path.</param>
public sealed record InclusionProof(string ProgramId, Timestamp AsOf, string StatementId, InclusionPath Path)
{
    private static readonly int MaxPath = BitOperations.Log2(MerkleSumTree.MaxTreeSize);

    /// <summary>Parses the file strictly.</summary>
    public static InclusionProof Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.InclusionProof, r => new InclusionProof(
        r.Id("program_id"),
        r.Time("as_of"),
        r.HexText("statement_id"),
        new InclusionPath(
            Hex.Decode(r.HexText("acct"), 32),
            Hex.Decode(r.HexText("salt"), 32),
            r.Amount("balance"),
            (int)r.Integer("leaf_index", 0, MerkleSumTree.MaxTreeSize - 1),
            r.Objects("path", 0, MaxPath, s => new PathStep(Hex.Decode(s.HexText("hash"), 32), s.Amount("sum"))))));

    /// <summary>The canonical JSON form.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = JsonBuild.Document(FormatTypes.InclusionProof);
        json["program_id"] = ProgramId;
        json["as_of"] = AsOf.Text;
        json["statement_id"] = StatementId;
        json["acct"] = Hex.Encode(Path.Account.Span);
        json["salt"] = Hex.Encode(Path.Salt.Span);
        json["balance"] = Path.Balance.ToString();
        json["leaf_index"] = Path.LeafIndex;
        json["path"] = JsonBuild.Objects(Path.Path.Select(s => new JsonObject { ["hash"] = Hex.Encode(s.Hash.Span), ["sum"] = s.Sum.ToString() }));
        return CanonicalJson.Serialize(json);
    }
}
