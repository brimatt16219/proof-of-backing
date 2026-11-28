using Pob.Core.Compact;
using Pob.Core.Json;

namespace Pob.Core.Formats;

/// <summary>A bank's agreement to a program registration, handed to the fintech as a file (ADR 0012).</summary>
/// <param name="ProgramId">The program id.</param>
/// <param name="BankId">The bank's onchain id, hex.</param>
/// <param name="Poster">The account that will post.</param>
/// <param name="Compact">The bank's signature over the registration.</param>
public sealed record ProgramApproval(string ProgramId, string BankId, ChainAddress Poster, CompactSignature Compact)
{
    /// <summary>Parses the file strictly.</summary>
    public static ProgramApproval Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.ProgramApproval, r => new ProgramApproval(
        r.Id("program_id"),
        r.HexText("bank_id"),
        r.Wrap("poster", () => ChainAddress.Parse(r.String("poster"))),
        r.Compact("compact")));

    /// <summary>The canonical JSON form.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = JsonBuild.Document(FormatTypes.ProgramApproval);
        json["program_id"] = ProgramId;
        json["bank_id"] = BankId;
        json["poster"] = Poster.Text;
        json["compact"] = Compact.ToJsonNode();
        return CanonicalJson.Serialize(json);
    }
}
