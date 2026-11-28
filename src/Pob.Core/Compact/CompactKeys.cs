using Pob.Core.Crypto;

namespace Pob.Core.Compact;

/// <summary>
/// Fixed-size identifiers used in compact messages and contracts: <c>SHA256(lp(id))</c> (spec section 6).
/// </summary>
/// <remarks>These inputs carry no domain tag. ADR 0005 explains why that is safe.</remarks>
public static class CompactKeys
{
    /// <summary>The key of a program id.</summary>
    public static byte[] ForProgram(string programId) => CryptoPrimitives.Sha256(TaggedInput.LengthPrefixed(programId));

    /// <summary>The key of an FBO account id.</summary>
    public static byte[] ForFboAccount(string fboAccountId) => CryptoPrimitives.Sha256(TaggedInput.LengthPrefixed(fboAccountId));
}
