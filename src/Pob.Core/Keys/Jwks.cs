using System.Text.Json;
using System.Text.Json.Nodes;
using Pob.Core.Json;

namespace Pob.Core.Keys;

/// <summary>
/// A JWK Set (RFC 7517 section 5) holding PoB public signing keys.
/// </summary>
public sealed class Jwks
{
    private readonly Dictionary<string, Jwk> _byThumbprint;

    /// <summary>Creates a key set. Two keys with the same thumbprint are rejected.</summary>
    public Jwks(IEnumerable<Jwk> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        Keys = [.. keys];
        _byThumbprint = new Dictionary<string, Jwk>(StringComparer.Ordinal);
        foreach (var key in Keys)
        {
            if (!_byThumbprint.TryAdd(key.Thumbprint, key))
            {
                throw new PobException(ErrorCodes.FormatJwk, "A JWKS must not list the same key twice.");
            }
        }
    }

    /// <summary>The keys, in document order.</summary>
    public IReadOnlyList<Jwk> Keys { get; }

    /// <summary>Parses a JWKS strictly: an object with exactly one member, <c>keys</c>.</summary>
    public static Jwks Parse(string json)
    {
        using var doc = StrictJson.Parse(json);
        return Parse(doc.RootElement);
    }

    /// <summary>Parses a JWKS strictly from a JSON element.</summary>
    public static Jwks Parse(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new PobException(ErrorCodes.FormatJwk, "A JWKS must be a JSON object.");
        }
        JsonElement? keys = null;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name != "keys")
            {
                throw new PobException(ErrorCodes.FormatJwk, $"Unknown JWKS member \"{property.Name}\".");
            }
            keys = property.Value;
        }
        if (keys is not { ValueKind: JsonValueKind.Array } array)
        {
            throw new PobException(ErrorCodes.FormatJwk, "A JWKS must have a \"keys\" array.");
        }
        return new Jwks(array.EnumerateArray().Select(Jwk.Parse));
    }

    /// <summary>Finds a key by <c>kid</c> (the RFC 7638 thumbprint), or null.</summary>
    public Jwk? Find(string kid) => _byThumbprint.GetValueOrDefault(kid);

    /// <summary>The key set as canonical JSON.</summary>
    public byte[] ToCanonicalJson()
    {
        var array = new JsonArray();
        foreach (var key in Keys)
        {
            array.Add(key.ToJsonNode());
        }
        return CanonicalJson.Serialize(new JsonObject { ["keys"] = array });
    }
}
