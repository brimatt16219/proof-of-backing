using System.Text.Json.Nodes;
using Pob.Core.Compact;
using Pob.Core.Formats;
using Pob.Core.Json;
using Pob.Core.Jws;
using Pob.Core.Keys;

namespace Pob.Core.Attestations;

/// <summary>The fields a bank chooses when it attests one account.</summary>
/// <param name="BankId">The bank id.</param>
/// <param name="BankName">The bank name.</param>
/// <param name="ProgramId">The program id.</param>
/// <param name="FboAccountId">The FBO account label.</param>
/// <param name="AsOf">The cutoff.</param>
/// <param name="Currency">The currency code.</param>
/// <param name="LedgerBalance">The ledger balance.</param>
/// <param name="IssuedAt">When the bank signs.</param>
/// <param name="Nonce">16 lowercase hex characters.</param>
public sealed record AttestationDraft(
    string BankId,
    string BankName,
    string ProgramId,
    string FboAccountId,
    Timestamp AsOf,
    string Currency,
    Amount LedgerBalance,
    Timestamp IssuedAt,
    string Nonce);

/// <summary>Signs bank attestations in both forms.</summary>
public static class AttestationIssuer
{
    /// <summary>Signs the compact digest, puts it in the payload and signs the payload as a JWS.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatSchema"/> when the result would not be a valid attestation.</exception>
    public static string Issue(AttestationDraft draft, ISigner signer)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var compact = new CompactAttestation(draft.ProgramId, draft.FboAccountId, draft.AsOf.UnixSeconds, draft.LedgerBalance, draft.Nonce);
        var payload = new BankAttestation
        {
            BankId = draft.BankId,
            BankName = draft.BankName,
            ProgramId = draft.ProgramId,
            FboAccountId = draft.FboAccountId,
            AsOf = draft.AsOf,
            Currency = draft.Currency,
            LedgerBalance = draft.LedgerBalance,
            IssuedAt = draft.IssuedAt,
            Nonce = draft.Nonce,
            Compact = CompactSignature.Sign(compact.Preimage(), signer),
        }.ToCanonicalJson();
        BankAttestation.Parse(payload);
        return PobJws.Sign(JwsTypes.Attestation, payload, signer);
    }
}

/// <summary>The bank API response <c>{"attestations": [...]}</c> (spec section 10).</summary>
public static class AttestationResponse
{
    /// <summary>Parses a response strictly.</summary>
    public static IReadOnlyList<string> Parse(ReadOnlyMemory<byte> utf8)
    {
        using var doc = StrictJson.Parse(utf8);
        return new ObjectReader(doc.RootElement, "attestations response")
            .Finish(r => r.Strings("attestations", 1, ProgramFields.MaxFboAccounts, r.AsJws));
    }

    /// <summary>Formats a response.</summary>
    public static byte[] Format(IEnumerable<string> attestations) =>
        CanonicalJson.Serialize(new JsonObject { ["attestations"] = JsonBuild.Strings(attestations) });
}
