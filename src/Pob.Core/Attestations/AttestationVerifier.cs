using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;

namespace Pob.Core.Attestations;

/// <summary>A failed check: a catalog id and an explanation.</summary>
/// <param name="CheckId">The catalog id.</param>
/// <param name="Detail">The explanation.</param>
public sealed record CheckFailure(string CheckId, string Detail);

/// <summary>What every attestation in a statement must match.</summary>
/// <param name="ProgramId">The program id.</param>
/// <param name="BankId">The bank id.</param>
/// <param name="Currency">The currency code.</param>
/// <param name="AsOf">The statement cutoff.</param>
/// <param name="FboAccounts">The program's declared FBO accounts.</param>
public sealed record AttestationExpectation(string ProgramId, string BankId, string Currency, Timestamp AsOf, IReadOnlyList<string> FboAccounts);

/// <summary>Verifies bank attestations one by one and as a set (spec sections 4 to 6).</summary>
public static class AttestationVerifier
{
    /// <summary>
    /// Verifies one attestation: JWS, format and compact signature. Exactly one of the two results is not null.
    /// </summary>
    public static (BankAttestation? Attestation, CheckFailure? Failure) Open(string jws, Jwks bankKeys)
    {
        ArgumentNullException.ThrowIfNull(bankKeys);
        var verification = PobJws.Verify(jws, JwsTypes.Attestation, bankKeys);
        if (!verification.IsValid)
        {
            var id = verification.FailureCode == ErrorCodes.FormatCanonical ? "attestation.format" : "attestation.signature";
            return (null, new CheckFailure(id, verification.Detail));
        }

        BankAttestation attestation;
        try
        {
            attestation = BankAttestation.Parse(verification.Payload);
        }
        catch (PobException ex)
        {
            return (null, new CheckFailure("attestation.format", ex.Message));
        }

        var code = attestation.Compact.Check(attestation.ToCompact().Preimage(), bankKeys.Find(verification.Kid!)!);
        return code is null
            ? (attestation, null)
            : (null, new CheckFailure("attestation.compact", $"The compact signature of {attestation.FboAccountId} failed with {code}."));
    }

    /// <summary>Checks that the attestations belong together and cover each declared account exactly once.</summary>
    public static CheckFailure? CheckSet(IReadOnlyList<BankAttestation> attestations, AttestationExpectation expected)
    {
        ArgumentNullException.ThrowIfNull(attestations);
        ArgumentNullException.ThrowIfNull(expected);
        foreach (var a in attestations)
        {
            if (a.ProgramId != expected.ProgramId || a.BankId != expected.BankId || a.Currency != expected.Currency)
            {
                return new CheckFailure("attestation.binding", $"The attestation of {a.FboAccountId} is for another program, bank or currency.");
            }
            if (a.AsOf.Text != expected.AsOf.Text)
            {
                return new CheckFailure("attestation.freshness", $"The attestation of {a.FboAccountId} is for {a.AsOf}, not {expected.AsOf}.");
            }
        }
        var attested = attestations.Select(a => a.FboAccountId).Order(StringComparer.Ordinal);
        return attested.SequenceEqual(expected.FboAccounts.Order(StringComparer.Ordinal), StringComparer.Ordinal)
            ? null
            : new CheckFailure("attestation.accounts", "The attested FBO accounts are not exactly the declared ones.");
    }
}
