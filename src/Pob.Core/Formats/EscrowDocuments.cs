using System.Text.Json.Nodes;
using Pob.Core.Crypto;
using Pob.Core.Json;
using Pob.Core.Keys;
using Pob.Core.Tree;

namespace Pob.Core.Formats;

/// <summary>The first line of the escrow plaintext (spec section 7). It holds the daily secret, so it is private.</summary>
public sealed record EscrowManifest
{
    /// <summary>The program id.</summary>
    public required string ProgramId { get; init; }

    /// <summary>The cutoff.</summary>
    public required Timestamp AsOf { get; init; }

    /// <summary>The compact statement digest, hex.</summary>
    public required string StatementDigest { get; init; }

    /// <summary>The daily secret, 32 bytes.</summary>
    public required ReadOnlyMemory<byte> DailySecret { get; init; }

    /// <summary>The number of records.</summary>
    public required int RecordCount { get; init; }

    /// <summary>Total liabilities.</summary>
    public required Amount Liabilities { get; init; }

    /// <summary>Total receivables.</summary>
    public required Amount Receivables { get; init; }

    /// <summary>Parses the manifest strictly.</summary>
    public static EscrowManifest Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.EscrowManifest, r => new EscrowManifest
    {
        ProgramId = r.Id("program_id"),
        AsOf = r.Time("as_of"),
        StatementDigest = r.HexText("statement_digest"),
        DailySecret = Hex.Decode(r.HexText("daily_secret"), 32),
        RecordCount = (int)r.Integer("record_count", 0, MerkleSumTree.MaxTreeSize),
        Liabilities = r.Amount("liabilities"),
        Receivables = r.Amount("receivables"),
    });

    /// <summary>The canonical JSON form.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = JsonBuild.Document(FormatTypes.EscrowManifest);
        json["program_id"] = ProgramId;
        json["as_of"] = AsOf.Text;
        json["statement_digest"] = StatementDigest;
        json["daily_secret"] = Hex.Encode(DailySecret.Span);
        json["record_count"] = RecordCount;
        json["liabilities"] = Liabilities.ToString();
        json["receivables"] = Receivables.ToString();
        return CanonicalJson.Serialize(json);
    }
}

/// <summary>The authenticated header of an escrow bundle.</summary>
/// <param name="ProgramId">The program id.</param>
/// <param name="AsOf">The cutoff.</param>
/// <param name="StatementDigest">The compact statement digest, hex.</param>
/// <param name="RecipientKid">The escrow agent's key thumbprint.</param>
/// <param name="Epk">The ephemeral public key, with no optional members.</param>
public sealed record EscrowHeader(string ProgramId, Timestamp AsOf, string StatementDigest, string RecipientKid, Jwk Epk)
{
    /// <summary>The canonical JSON used as additional authenticated data.</summary>
    public byte[] ToCanonicalJson() => CanonicalJson.Serialize(AddTo(new JsonObject()));

    internal static EscrowHeader Read(ObjectReader r)
    {
        var header = new EscrowHeader(
            r.Id("program_id"),
            r.Time("as_of"),
            r.HexText("statement_digest"),
            r.Kid("recipient_kid"),
            r.Wrap("epk", () => Jwk.Parse(r.Take("epk"))));
        return header.Epk is { Kid: null, Alg: null, Use: null } ? header : throw r.Fail("epk", "must have only kty, crv, x and y");
    }

    internal JsonObject AddTo(JsonObject json)
    {
        json["program_id"] = ProgramId;
        json["as_of"] = AsOf.Text;
        json["statement_digest"] = StatementDigest;
        json["recipient_kid"] = RecipientKid;
        json["epk"] = Epk.ToJsonNode();
        return json;
    }
}

/// <summary>An encrypted escrow bundle (spec section 7).</summary>
/// <param name="Header">The authenticated header.</param>
/// <param name="HkdfSalt">The HKDF salt, 32 bytes.</param>
/// <param name="Nonce">The AES-GCM nonce, 12 bytes.</param>
/// <param name="Ciphertext">The encrypted ledger.</param>
/// <param name="Tag">The AES-GCM tag, 16 bytes.</param>
public sealed record EscrowBundle(EscrowHeader Header, byte[] HkdfSalt, byte[] Nonce, byte[] Ciphertext, byte[] Tag)
{
    /// <summary>Parses the bundle strictly.</summary>
    public static EscrowBundle Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.EscrowBundle, r => new EscrowBundle(
        EscrowHeader.Read(r),
        r.Base64Url("hkdf_salt", 32, 32),
        r.Base64Url("nonce", 12, 12),
        r.Base64Url("ciphertext", 1, int.MaxValue),
        r.Base64Url("tag", 16, 16)));

    /// <summary>The bundle hash: SHA-256 of the canonical JSON, hex.</summary>
    public string BundleHash() => Hex.Encode(CryptoPrimitives.Sha256(ToCanonicalJson()));

    /// <summary>The canonical JSON form.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = Header.AddTo(JsonBuild.Document(FormatTypes.EscrowBundle));
        json["hkdf_salt"] = Base64UrlStrict.Encode(HkdfSalt);
        json["nonce"] = Base64UrlStrict.Encode(Nonce);
        json["ciphertext"] = Base64UrlStrict.Encode(Ciphertext);
        json["tag"] = Base64UrlStrict.Encode(Tag);
        return CanonicalJson.Serialize(json);
    }
}
