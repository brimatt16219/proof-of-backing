using Pob.Core.Compact;
using Pob.Core.Json;

namespace Pob.Core.Formats;

/// <summary>The payload of a bank attestation (spec section 4).</summary>
public sealed record BankAttestation
{
    /// <summary>The bank id.</summary>
    public required string BankId { get; init; }

    /// <summary>The bank name.</summary>
    public required string BankName { get; init; }

    /// <summary>The program id.</summary>
    public required string ProgramId { get; init; }

    /// <summary>The bank's opaque FBO account label.</summary>
    public required string FboAccountId { get; init; }

    /// <summary>The cutoff.</summary>
    public required Timestamp AsOf { get; init; }

    /// <summary>The currency code.</summary>
    public required string Currency { get; init; }

    /// <summary>The attested ledger balance.</summary>
    public required Amount LedgerBalance { get; init; }

    /// <summary>When the bank signed. Not before the cutoff.</summary>
    public required Timestamp IssuedAt { get; init; }

    /// <summary>Exactly 16 lowercase hex characters.</summary>
    public required string Nonce { get; init; }

    /// <summary>The bank's compact signature.</summary>
    public required CompactSignature Compact { get; init; }

    /// <summary>Parses the payload strictly.</summary>
    public static BankAttestation Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.BankAttestation, r =>
    {
        var value = new BankAttestation
        {
            BankId = r.Id("bank_id"),
            BankName = r.Text("bank_name", 1, 200),
            ProgramId = r.Id("program_id"),
            FboAccountId = r.Id("fbo_account_id"),
            AsOf = r.Time("as_of"),
            Currency = r.Currency("currency"),
            LedgerBalance = r.Amount("ledger_balance"),
            IssuedAt = r.Time("issued_at"),
            Nonce = r.HexText("nonce", 8),
            Compact = r.Compact("compact"),
        };
        return value.IssuedAt.Value >= value.AsOf.Value ? value : throw r.Fail("issued_at", "must not be before as_of");
    });

    /// <summary>The fields the compact signature covers.</summary>
    public CompactAttestation ToCompact() => new(ProgramId, FboAccountId, AsOf.UnixSeconds, LedgerBalance, Nonce);

    /// <summary>The canonical JSON payload.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = JsonBuild.Document(FormatTypes.BankAttestation);
        json["bank_id"] = BankId;
        json["bank_name"] = BankName;
        json["program_id"] = ProgramId;
        json["fbo_account_id"] = FboAccountId;
        json["as_of"] = AsOf.Text;
        json["currency"] = Currency;
        json["ledger_balance"] = LedgerBalance.ToString();
        json["issued_at"] = IssuedAt.Text;
        json["nonce"] = Nonce;
        json["compact"] = Compact.ToJsonNode();
        return CanonicalJson.Serialize(json);
    }
}
