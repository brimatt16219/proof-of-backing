using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Pob.Core.Json;

namespace Pob.Core.Keys;

/// <summary>
/// JWK thumbprints (RFC 7638): SHA-256 over the canonical JSON of the key type's required members, base64url encoded.
/// </summary>
public static class JwkThumbprint
{
    /// <summary>Computes the thumbprint from the required members of a key (for EC: crv, kty, x, y).</summary>
    public static string Compute(IReadOnlyDictionary<string, string> requiredMembers)
    {
        ArgumentNullException.ThrowIfNull(requiredMembers);
        var obj = new JsonObject();
        foreach (var (name, value) in requiredMembers)
        {
            obj[name] = value;
        }
        return Base64UrlStrict.Encode(SHA256.HashData(CanonicalJson.Serialize(obj)));
    }
}
