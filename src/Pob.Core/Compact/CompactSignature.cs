using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pob.Core.Crypto;
using Pob.Core.Keys;

namespace Pob.Core.Compact;

/// <summary>
/// A P-256 signature over a compact digest, in the form contracts accept (spec section 6).
/// </summary>
/// <remarks>
/// The digest is the ECDSA message hash itself and is not hashed again. Only low-s signatures are accepted,
/// because the contract library rejects high-s ones (ADR 0005).
/// </remarks>
public sealed class CompactSignature
{
    private static readonly BigInteger Order = BigInteger.Parse(
        "0ffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551",
        NumberStyles.AllowHexSpecifier,
        CultureInfo.InvariantCulture);

    private static readonly BigInteger HalfOrder = Order / 2;

    /// <summary>Creates a signature from its three 32-byte parts.</summary>
    public CompactSignature(ReadOnlyMemory<byte> digest, ReadOnlyMemory<byte> r, ReadOnlyMemory<byte> s)
    {
        if (digest.Length != 32 || r.Length != 32 || s.Length != 32)
        {
            throw Fail("digest, r and s must be 32 bytes each.");
        }
        Digest = digest;
        R = r;
        S = s;
    }

    /// <summary>The signed digest.</summary>
    public ReadOnlyMemory<byte> Digest { get; }

    /// <summary>The r value, big-endian.</summary>
    public ReadOnlyMemory<byte> R { get; }

    /// <summary>The s value, big-endian.</summary>
    public ReadOnlyMemory<byte> S { get; }

    /// <summary>Signs a preimage and normalizes the signature to low-s.</summary>
    public static CompactSignature Sign(ReadOnlySpan<byte> preimage, ISigner signer)
    {
        ArgumentNullException.ThrowIfNull(signer);
        var signature = signer.Sign(preimage);
        if (signature.Length != 64)
        {
            throw Fail("The signer must return a 64-byte signature.");
        }
        var s = signature[32..];
        var value = ToInteger(s);
        if (value > HalfOrder)
        {
            var low = (Order - value).ToByteArray(isUnsigned: true, isBigEndian: true);
            s = new byte[32];
            low.CopyTo(s, 32 - low.Length);
        }
        return new CompactSignature(CryptoPrimitives.Sha256(preimage), signature.AsMemory(0, 32), s);
    }

    /// <summary>
    /// Checks the digest against the preimage, then the signature against the key.
    /// Returns null when valid, otherwise the failing error code.
    /// </summary>
    public string? Check(ReadOnlySpan<byte> preimage, Jwk key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!Digest.Span.SequenceEqual(CryptoPrimitives.Sha256(preimage)))
        {
            return ErrorCodes.CompactDigest;
        }
        var r = ToInteger(R.Span);
        var s = ToInteger(S.Span);
        if (r.IsZero || r >= Order || s.IsZero || s > HalfOrder)
        {
            return ErrorCodes.CompactSignature;
        }
        using var ecdsa = key.ToECDsa();
        byte[] signature = [.. R.Span, .. S.Span];
        return ecdsa.VerifyHash(Digest.Span, signature, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
            ? null
            : ErrorCodes.CompactSignature;
    }

    /// <summary>The JSON form: <c>digest</c>, <c>r</c> and <c>s</c> as lowercase hex.</summary>
    public JsonObject ToJsonNode() => new()
    {
        ["digest"] = Hex.Encode(Digest.Span),
        ["r"] = Hex.Encode(R.Span),
        ["s"] = Hex.Encode(S.Span),
    };

    /// <summary>Parses the JSON form strictly.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.CompactFormat"/> when malformed.</exception>
    public static CompactSignature Parse(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Fail("A compact signature must be a JSON object.");
        }
        byte[]? digest = null, r = null, s = null;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String || !Hex.TryDecode(property.Value.GetString(), 32, out var bytes))
            {
                throw Fail($"\"{property.Name}\" must be 64 lowercase hex characters.");
            }
            switch (property.Name)
            {
                case "digest":
                    digest = bytes;
                    break;
                case "r":
                    r = bytes;
                    break;
                case "s":
                    s = bytes;
                    break;
                default:
                    throw Fail($"Unknown member \"{property.Name}\".");
            }
        }
        if (digest is null || r is null || s is null)
        {
            throw Fail("A compact signature must have digest, r and s.");
        }
        return new CompactSignature(digest, r, s);
    }

    private static BigInteger ToInteger(ReadOnlySpan<byte> bytes) => new(bytes, isUnsigned: true, isBigEndian: true);

    private static PobException Fail(string message) => new(ErrorCodes.CompactFormat, message);
}
