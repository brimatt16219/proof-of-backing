using Pob.Core.Crypto;

namespace Pob.Core.Compact;

/// <summary>
/// The bank attestation fields covered by the compact signature (spec section 6).
/// </summary>
/// <param name="ProgramId">The program id.</param>
/// <param name="FboAccountId">The bank's opaque FBO account label.</param>
/// <param name="AsOfUnix">The cutoff in Unix seconds.</param>
/// <param name="LedgerBalance">The attested ledger balance.</param>
/// <param name="Nonce">The attestation nonce, hashed as its UTF-8 text.</param>
public sealed record CompactAttestation(string ProgramId, string FboAccountId, ulong AsOfUnix, Amount LedgerBalance, string Nonce)
{
    /// <summary>The exact bytes that are hashed and signed.</summary>
    public byte[] Preimage() => new TaggedInput(DomainTags.Attestation)
        .Append(CompactKeys.ForProgram(ProgramId))
        .Append(CompactKeys.ForFboAccount(FboAccountId))
        .AppendU64(AsOfUnix)
        .AppendU64(LedgerBalance)
        .Append(CryptoPrimitives.Sha256(TaggedInput.EncodeUtf8(Nonce)))
        .ToArray();

    /// <summary>The attestation digest.</summary>
    public byte[] Digest() => CryptoPrimitives.Sha256(Preimage());
}
