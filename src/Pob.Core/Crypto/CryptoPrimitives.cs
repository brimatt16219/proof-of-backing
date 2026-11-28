using System.Security.Cryptography;

namespace Pob.Core.Crypto;

/// <summary>
/// Thin wrappers over <see cref="System.Security.Cryptography"/> for the primitives in spec section 3.
/// No primitive is implemented here; each call goes to the platform implementation.
/// </summary>
public static class CryptoPrimitives
{
    /// <summary>SHA-256, full 32-byte output.</summary>
    public static byte[] Sha256(ReadOnlySpan<byte> data) => SHA256.HashData(data);

    /// <summary>HMAC-SHA-256.</summary>
    public static byte[] HmacSha256(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data) => HMACSHA256.HashData(key, data);

    /// <summary>HKDF-SHA-256 extract and expand (RFC 5869).</summary>
    public static byte[] HkdfSha256(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> info, int length)
    {
        var output = new byte[length];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, output, salt, info);
        return output;
    }
}
