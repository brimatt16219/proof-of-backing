using System.Security.Cryptography;
using System.Text;

namespace Pob.Core.Jws;

/// <summary>
/// The decoded parts of a JWS compact serialization (RFC 7515 section 7.1).
/// </summary>
/// <param name="HeaderBytes">The protected header bytes.</param>
/// <param name="PayloadBytes">The payload bytes.</param>
/// <param name="Signature">The signature bytes.</param>
/// <param name="SigningInput">ASCII of <c>BASE64URL(header) || '.' || BASE64URL(payload)</c>.</param>
public sealed record JwsParts(byte[] HeaderBytes, byte[] PayloadBytes, byte[] Signature, byte[] SigningInput);

/// <summary>
/// Parses JWS compact strings and verifies ES256 signatures (RFC 7515, RFC 7518 section 3.4).
/// </summary>
public static class JwsCompact
{
    /// <summary>Splits and decodes a compact JWS. Every segment must be non-empty canonical base64url.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.JwsFormat"/> when malformed.</exception>
    public static JwsParts Parse(string compact)
    {
        ArgumentNullException.ThrowIfNull(compact);
        var segments = compact.Split('.');
        if (segments.Length != 3 || segments.Any(s => s.Length == 0))
        {
            throw new PobException(ErrorCodes.JwsFormat, "A JWS compact string has exactly three non-empty segments.");
        }
        if (!Base64UrlStrict.TryDecode(segments[0], out var header) ||
            !Base64UrlStrict.TryDecode(segments[1], out var payload) ||
            !Base64UrlStrict.TryDecode(segments[2], out var signature))
        {
            throw new PobException(ErrorCodes.JwsFormat, "Each JWS segment must be canonical unpadded base64url.");
        }
        var signingInput = Encoding.ASCII.GetBytes($"{segments[0]}.{segments[1]}");
        return new JwsParts(header, payload, signature, signingInput);
    }

    /// <summary>Verifies an ES256 signature over the signing input. The signature must be 64 bytes (r || s).</summary>
    public static bool VerifyEs256(JwsParts parts, ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(key);
        return parts.Signature.Length == 64 &&
            key.VerifyData(parts.SigningInput, parts.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }
}
