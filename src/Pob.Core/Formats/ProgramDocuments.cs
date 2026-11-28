using System.Text.Json.Nodes;
using Pob.Core.Json;
using Pob.Core.Keys;
using Pob.Core.Tree;

namespace Pob.Core.Formats;

/// <summary>The bank part of a program configuration.</summary>
/// <param name="BankId">The bank id.</param>
/// <param name="JwksPath">The path of the bank's JWKS file.</param>
/// <param name="FboAccounts">The FBO account labels the program covers.</param>
public sealed record ProgramBank(string BankId, string JwksPath, IReadOnlyList<string> FboAccounts);

/// <summary>A witness named in the private configuration.</summary>
/// <param name="WitnessId">The witness id.</param>
/// <param name="JwksPath">The path of the witness's JWKS file.</param>
public sealed record WitnessFile(string WitnessId, string JwksPath);

/// <summary>The publisher's private program configuration (spec section 4).</summary>
public sealed record ProgramConfig
{
    /// <summary>The program id.</summary>
    public required string ProgramId { get; init; }

    /// <summary>The fintech id.</summary>
    public required string FintechId { get; init; }

    /// <summary>The fintech name.</summary>
    public required string FintechName { get; init; }

    /// <summary>The currency code.</summary>
    public required string Currency { get; init; }

    /// <summary>The IANA time zone of the daily cutoff.</summary>
    public required string CutoffTimeZone { get; init; }

    /// <summary>The smallest tree size.</summary>
    public required int MinTreeSize { get; init; }

    /// <summary>The bank.</summary>
    public required ProgramBank Bank { get; init; }

    /// <summary>The path of the fintech's private key.</summary>
    public required string SigningKeyPath { get; init; }

    /// <summary>The path of the escrow agent's public key.</summary>
    public required string EscrowRecipientPath { get; init; }

    /// <summary>The policy.</summary>
    public required Policy Policy { get; init; }

    /// <summary>Optional witnesses.</summary>
    public IReadOnlyList<WitnessFile> Witnesses { get; init; } = [];

    /// <summary>Parses the configuration strictly.</summary>
    public static ProgramConfig Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.Program, r => new ProgramConfig
    {
        ProgramId = r.Id("program_id"),
        FintechId = r.Id("fintech_id"),
        FintechName = r.Text("fintech_name", 1, 200),
        Currency = r.Currency("currency"),
        CutoffTimeZone = r.Text("cutoff_time_zone", 1, 64),
        MinTreeSize = (int)r.Integer("min_tree_size", 1, MerkleSumTree.MaxTreeSize),
        Bank = r.Object("bank", b => new ProgramBank(b.Id("bank_id"), b.Text("jwks", 1, 500), ProgramFields.FboAccounts(b))),
        SigningKeyPath = r.Text("signing_key", 1, 500),
        EscrowRecipientPath = r.Text("escrow_recipient_jwk", 1, 500),
        Policy = r.Object("policy", Policy.Read),
        Witnesses = r.Has("witnesses")
            ? ProgramFields.Unique(r, "witnesses", r.Objects("witnesses", 0, 100, w => new WitnessFile(w.Id("witness_id"), w.Text("jwks", 1, 500))), w => w.WitnessId)
            : [],
    });

    /// <summary>The canonical JSON form.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = JsonBuild.Document(FormatTypes.Program);
        json["program_id"] = ProgramId;
        json["fintech_id"] = FintechId;
        json["fintech_name"] = FintechName;
        json["currency"] = Currency;
        json["cutoff_time_zone"] = CutoffTimeZone;
        json["min_tree_size"] = MinTreeSize;
        json["bank"] = new JsonObject
        {
            ["bank_id"] = Bank.BankId,
            ["jwks"] = Bank.JwksPath,
            ["fbo_accounts"] = JsonBuild.Strings(Bank.FboAccounts),
        };
        json["signing_key"] = SigningKeyPath;
        json["escrow_recipient_jwk"] = EscrowRecipientPath;
        json["policy"] = Policy.ToJsonNode();
        if (Witnesses.Count > 0)
        {
            json["witnesses"] = JsonBuild.Objects(Witnesses.Select(w => new JsonObject { ["witness_id"] = w.WitnessId, ["jwks"] = w.JwksPath }));
        }
        return CanonicalJson.Serialize(json);
    }
}

/// <summary>A witness and its keys, as published.</summary>
/// <param name="WitnessId">The witness id.</param>
/// <param name="Jwks">The witness's public keys.</param>
public sealed record ProgramWitness(string WitnessId, Jwks Jwks);

/// <summary>The public program description (<c>program.public.json</c>, spec section 6).</summary>
public sealed record ProgramPublic
{
    /// <summary>The program id.</summary>
    public required string ProgramId { get; init; }

    /// <summary>The fintech id.</summary>
    public required string FintechId { get; init; }

    /// <summary>The fintech name.</summary>
    public required string FintechName { get; init; }

    /// <summary>The currency code.</summary>
    public required string Currency { get; init; }

    /// <summary>The bank id.</summary>
    public required string BankId { get; init; }

    /// <summary>The declared FBO account labels.</summary>
    public required IReadOnlyList<string> FboAccounts { get; init; }

    /// <summary>The witnesses, possibly none.</summary>
    public required IReadOnlyList<ProgramWitness> Witnesses { get; init; }

    /// <summary>The policy.</summary>
    public required Policy Policy { get; init; }

    /// <summary>Parses the description strictly.</summary>
    public static ProgramPublic Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.ProgramPublic, r =>
    {
        var (bankId, accounts) = r.Object("bank", b => (b.Id("bank_id"), ProgramFields.FboAccounts(b)));
        return new ProgramPublic
        {
            ProgramId = r.Id("program_id"),
            FintechId = r.Id("fintech_id"),
            FintechName = r.Text("fintech_name", 1, 200),
            Currency = r.Currency("currency"),
            BankId = bankId,
            FboAccounts = accounts,
            Witnesses = ProgramFields.Unique(
                r,
                "witnesses",
                r.Objects("witnesses", 0, 100, w => new ProgramWitness(w.Id("witness_id"), w.Wrap("jwks", () => Jwks.Parse(w.Take("jwks"))))),
                w => w.WitnessId),
            Policy = r.Object("policy", Policy.Read),
        };
    });

    /// <summary>The canonical JSON form.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = JsonBuild.Document(FormatTypes.ProgramPublic);
        json["program_id"] = ProgramId;
        json["fintech_id"] = FintechId;
        json["fintech_name"] = FintechName;
        json["currency"] = Currency;
        json["bank"] = new JsonObject { ["bank_id"] = BankId, ["fbo_accounts"] = JsonBuild.Strings(FboAccounts) };
        json["witnesses"] = JsonBuild.Objects(Witnesses.Select(w => new JsonObject
        {
            ["witness_id"] = w.WitnessId,
            ["jwks"] = JsonNode.Parse(w.Jwks.ToCanonicalJson()),
        }));
        json["policy"] = Policy.ToJsonNode();
        return CanonicalJson.Serialize(json);
    }
}

/// <summary>Fields shared by the program documents.</summary>
internal static class ProgramFields
{
    public const int MaxFboAccounts = 100;

    public static string[] FboAccounts(ObjectReader r) =>
        Unique(r, "fbo_accounts", r.Strings("fbo_accounts", 1, MaxFboAccounts, r.AsId), a => a);

    public static T[] Unique<T>(ObjectReader r, string name, T[] items, Func<T, string> key) =>
        items.Select(key).Distinct(StringComparer.Ordinal).Count() == items.Length ? items : throw r.Fail(name, "must not repeat an entry");
}
