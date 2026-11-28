using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pob.Core.Json;

namespace Pob.Core.Keys;

/// <summary>
/// A public P-256 signing key as a JWK (RFC 7517). PoB only accepts EC P-256 keys used for ES256.
/// </summary>
/// <param name="X">The x coordinate, base64url, 32 bytes.</param>
/// <param name="Y">The y coordinate, base64url, 32 bytes.</param>
/// <param name="Kid">The key id; when present it must equal the RFC 7638 thumbprint.</param>
/// <param name="Alg">Optional algorithm; when present it must be ES256.</param>
/// <param name="Use">Optional public key use; when present it must be "sig".</param>
public sealed record Jwk(string X, string Y, string? Kid, string? Alg, string? Use)
{
    private static readonly HashSet<string> AllowedMembers = ["kty", "crv", "x", "y", "kid", "alg", "use"];

    /// <summary>The key type, always "EC".</summary>
    public static string Kty => "EC";

    /// <summary>The curve, always "P-256".</summary>
    public static string Crv => "P-256";

    /// <summary>The RFC 7638 thumbprint of this key.</summary>
    public string Thumbprint => JwkThumbprint.Compute(new Dictionary<string, string>
    {
        ["crv"] = Crv,
        ["kty"] = Kty,
        ["x"] = X,
        ["y"] = Y,
    });

    /// <summary>Builds the public JWK of a P-256 signing key, with <c>kid</c> set to its thumbprint, <c>alg</c> ES256 and <c>use</c> sig.</summary>
    public static Jwk FromECDsa(ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var bare = FromParameters(key.ExportParameters(includePrivateParameters: false));
        return bare with { Kid = bare.Thumbprint, Alg = "ES256", Use = "sig" };
    }

    /// <summary>Builds a public JWK with no optional members from P-256 parameters.</summary>
    public static Jwk FromParameters(ECParameters parameters)
    {
        return parameters.Curve.Oid?.Value == EcdsaSigner.P256Oid
            ? new Jwk(Base64UrlStrict.Encode(parameters.Q.X), Base64UrlStrict.Encode(parameters.Q.Y), null, null, null)
            : throw new PobException(ErrorCodes.FormatKey, "Only P-256 keys are supported.");
    }

    /// <summary>Parses a JWK strictly from JSON text.</summary>
    public static Jwk Parse(string json)
    {
        using var doc = StrictJson.Parse(json);
        return Parse(doc.RootElement);
    }

    /// <summary>Parses a JWK strictly from a JSON element.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatJwk"/> when the key is outside the PoB profile.</exception>
    public static Jwk Parse(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Fail("A JWK must be a JSON object.");
        }
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name == "d")
            {
                throw Fail("A public key set must not contain private key material (\"d\").");
            }
            if (!AllowedMembers.Contains(property.Name))
            {
                throw Fail($"Unknown JWK member \"{property.Name}\".");
            }
            if (property.Value.ValueKind != JsonValueKind.String)
            {
                throw Fail($"JWK member \"{property.Name}\" must be a string.");
            }
            values[property.Name] = property.Value.GetString()!;
        }

        if (values.GetValueOrDefault("kty") != "EC" || values.GetValueOrDefault("crv") != "P-256")
        {
            throw Fail("Only EC P-256 keys are supported.");
        }
        if (!values.TryGetValue("x", out var x) || !values.TryGetValue("y", out var y))
        {
            throw Fail("A JWK must have x and y.");
        }
        if (!IsCoordinate(x) || !IsCoordinate(y))
        {
            throw Fail("x and y must be canonical base64url of 32 bytes.");
        }
        var alg = values.GetValueOrDefault("alg");
        if (alg is not null and not "ES256")
        {
            throw Fail("alg must be ES256.");
        }
        var use = values.GetValueOrDefault("use");
        if (use is not null and not "sig")
        {
            throw Fail("use must be sig.");
        }

        var jwk = new Jwk(x, y, values.GetValueOrDefault("kid"), alg, use);
        if (jwk.Kid is not null && jwk.Kid != jwk.Thumbprint)
        {
            throw Fail("kid must equal the RFC 7638 thumbprint of the key.");
        }
        using (jwk.ToECDsa())
        {
            return jwk;
        }
    }

    /// <summary>Creates a verifying key. Points that are not on P-256 are rejected.</summary>
    public ECDsa ToECDsa() => Import(ECDsa.Create);

    /// <summary>Creates a key agreement public key. Points that are not on P-256 are rejected.</summary>
    public ECDiffieHellman ToEcdh() => Import(ECDiffieHellman.Create);

    private T Import<T>(Func<ECParameters, T> create)
    {
        try
        {
            return create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = Base64UrlStrict.Decode(X), Y = Base64UrlStrict.Decode(Y) },
            });
        }
        catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
        {
            // Windows CNG reports an off-curve point as PlatformNotSupportedException.
            throw new PobException(ErrorCodes.FormatJwk, "The JWK is not a valid P-256 public key.", ex);
        }
    }

    /// <summary>The JWK as a JSON object (members that are null are omitted).</summary>
    public JsonObject ToJsonNode()
    {
        var obj = new JsonObject
        {
            ["kty"] = Kty,
            ["crv"] = Crv,
            ["x"] = X,
            ["y"] = Y,
        };
        if (Kid is not null)
        {
            obj["kid"] = Kid;
        }
        if (Alg is not null)
        {
            obj["alg"] = Alg;
        }
        if (Use is not null)
        {
            obj["use"] = Use;
        }
        return obj;
    }

    private static bool IsCoordinate(string value) => Base64UrlStrict.TryDecode(value, out var bytes) && bytes.Length == 32;

    private static PobException Fail(string message) => new(ErrorCodes.FormatJwk, message);
}
