using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pob.Core.Json;
using Pob.Core.Keys;

namespace Pob.Core.Jws;

/// <summary>
/// The result of verifying a PoB JWS.
/// </summary>
/// <param name="IsValid">True when every check passed.</param>
/// <param name="FailureCode">The first failing check's error code, or null.</param>
/// <param name="Detail">A readable explanation of the failure, or empty.</param>
/// <param name="Payload">The canonical payload bytes when valid, otherwise empty.</param>
/// <param name="Kid">The header <c>kid</c> when it could be read, otherwise null.</param>
public sealed record JwsVerification(bool IsValid, string? FailureCode, string Detail, byte[] Payload, string? Kid)
{
    internal static JwsVerification Fail(string code, string detail, string? kid = null) => new(false, code, detail, [], kid);
}

/// <summary>
/// The PoB JWS profile: ES256, a canonical protected header of exactly <c>alg</c>, <c>kid</c> and <c>typ</c>,
/// and a canonical JSON payload (spec sections 3 and 4).
/// </summary>
public static class PobJws
{
    /// <summary>Signs a canonical JSON payload and returns the compact JWS.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatCanonical"/> when the payload is not canonical.</exception>
    public static string Sign(string typ, byte[] canonicalPayload, ISigner signer)
    {
        ArgumentNullException.ThrowIfNull(canonicalPayload);
        ArgumentNullException.ThrowIfNull(signer);
        if (!CanonicalJson.IsCanonical(canonicalPayload))
        {
            throw new PobException(ErrorCodes.FormatCanonical, "JWS payloads must be RFC 8785 canonical JSON.");
        }
        var header = CanonicalJson.Serialize(new JsonObject
        {
            ["alg"] = "ES256",
            ["kid"] = signer.PublicKey.Kid,
            ["typ"] = typ,
        });
        var signingInput = $"{Base64UrlStrict.Encode(header)}.{Base64UrlStrict.Encode(canonicalPayload)}";
        var signature = signer.Sign(Encoding.ASCII.GetBytes(signingInput));
        return $"{signingInput}.{Base64UrlStrict.Encode(signature)}";
    }

    /// <summary>
    /// Verifies a PoB JWS: format, header profile and <c>typ</c>, key lookup by <c>kid</c>, signature and payload canonical form.
    /// </summary>
    public static JwsVerification Verify(string compact, string expectedTyp, Jwks keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        JwsParts parts;
        try
        {
            parts = JwsCompact.Parse(compact);
        }
        catch (PobException ex)
        {
            return JwsVerification.Fail(ErrorCodes.JwsFormat, ex.Message);
        }

        var (kid, headerError) = ReadHeader(parts.HeaderBytes, expectedTyp);
        if (headerError is not null)
        {
            return JwsVerification.Fail(ErrorCodes.JwsHeader, headerError, kid);
        }

        var key = keys.Find(kid!);
        if (key is null)
        {
            return JwsVerification.Fail(ErrorCodes.JwsKid, $"Key {kid} is not in the trusted key set.", kid);
        }

        using (var ecdsa = key.ToECDsa())
        {
            if (!JwsCompact.VerifyEs256(parts, ecdsa))
            {
                return JwsVerification.Fail(ErrorCodes.JwsSignature, "The signature does not verify.", kid);
            }
        }

        if (!CanonicalJson.IsCanonical(parts.PayloadBytes))
        {
            return JwsVerification.Fail(ErrorCodes.FormatCanonical, "The payload is not RFC 8785 canonical JSON.", kid);
        }
        return new JwsVerification(true, null, string.Empty, parts.PayloadBytes, kid);
    }

    private static (string? Kid, string? Error) ReadHeader(byte[] header, string expectedTyp)
    {
        if (!CanonicalJson.IsCanonical(header))
        {
            return (null, "The protected header must be canonical JSON.");
        }
        using var doc = StrictJson.Parse(header);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return (null, "The protected header must be a JSON object.");
        }
        string? alg = null, kid = null, typ = null;
        foreach (var property in root.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String)
            {
                return (kid, $"Header member \"{property.Name}\" must be a string.");
            }
            var value = property.Value.GetString();
            switch (property.Name)
            {
                case "alg":
                    alg = value;
                    break;
                case "kid":
                    kid = value;
                    break;
                case "typ":
                    typ = value;
                    break;
                default:
                    return (kid, $"Header member \"{property.Name}\" is not allowed.");
            }
        }
        if (alg != "ES256")
        {
            return (kid, "alg must be ES256.");
        }
        if (string.IsNullOrEmpty(kid))
        {
            return (kid, "kid is required.");
        }
        if (typ != expectedTyp)
        {
            return (kid, $"typ must be {expectedTyp}.");
        }
        return (kid, null);
    }
}
