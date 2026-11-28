using System.Security.Cryptography;
using System.Text;
using Pob.Core.Json;
using Pob.Core.Keys;

namespace Pob.Core.Tests.Primitives;

/// <summary>
/// JWK and JWKS handling (RFC 7517) and thumbprints (RFC 7638).
/// </summary>
public class JwkTests
{
    [Fact]
    public void Rfc7638_section_3_1_thumbprint_example()
    {
        var members = new Dictionary<string, string>
        {
            ["kty"] = "RSA",
            ["n"] = "0vx7agoebGcQSuuPiLJXZptN9nndrQmbXEps2aiAFbWhM78LhWx4cbbfAAtVT86zwu1RK7aPFFxuhDR1L6tSoc_BJECPebWKRXjBZCiFV4n3oknjhMstn64tZ_2W-5JsGY4Hc5n9yBXArwl93lqt7_RN5w6Cf0h4QyQ5v-65YGjQR0_FDW2QvzqY368QQMicAtaSqzs8KJZgnYb9c7d0zgdAZHzu6qMQvRL5hajrn1n91CbOpbISD08qNLyrdkt-bFTWhAI4vMQFh6WeZu0fM4lFd2NcRwr3XPksINHaQ-G_xBniIqbw0Ls1jF44-csFCur-kEgU8awapJzKnqDKgw",
            ["e"] = "AQAB",
        };

        JwkThumbprint.Compute(members).ShouldBe("NzbLsXh8uDCcd-6MNwXF4W_7noWXFZAfHkxZsRGC9Xs");
    }

    [Fact]
    public void Ec_thumbprint_hashes_crv_kty_x_y_in_canonical_order()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var jwk = Jwk.FromECDsa(key);
        var json = $"{{\"crv\":\"P-256\",\"kty\":\"EC\",\"x\":\"{jwk.X}\",\"y\":\"{jwk.Y}\"}}";

        jwk.Thumbprint.ShouldBe(Base64UrlStrict.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(json))));
        jwk.Kid.ShouldBe(jwk.Thumbprint);
        jwk.Alg.ShouldBe("ES256");
        jwk.Use.ShouldBe("sig");
    }

    [Fact]
    public void Public_jwk_round_trips_through_json()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var jwk = Jwk.FromECDsa(key);
        var text = Encoding.UTF8.GetString(CanonicalJson.Serialize(jwk.ToJsonNode()));

        var parsed = Jwk.Parse(text);

        parsed.ShouldBe(jwk);
        text.ShouldNotContain("\"d\"");
    }

    [Fact]
    public void Jwk_converts_back_to_a_verifying_key()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var data = "hello"u8.ToArray();
        var sig = key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        using var pub = Jwk.FromECDsa(key).ToECDsa();

        pub.VerifyData(data, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation).ShouldBeTrue();
    }

    [Theory]
    [InlineData("{\"kty\":\"EC\",\"crv\":\"P-256\",\"x\":\"X\",\"y\":\"Y\",\"extra\":1}")]
    [InlineData("{\"kty\":\"EC\",\"crv\":\"P-256\",\"x\":\"X\",\"y\":\"Y\",\"d\":\"D\"}")]
    [InlineData("{\"kty\":\"EC\",\"crv\":\"P-384\",\"x\":\"X\",\"y\":\"Y\"}")]
    [InlineData("{\"kty\":\"RSA\",\"crv\":\"P-256\",\"x\":\"X\",\"y\":\"Y\"}")]
    [InlineData("{\"kty\":\"EC\",\"crv\":\"P-256\",\"x\":\"X\"}")]
    [InlineData("{\"kty\":\"EC\",\"crv\":\"P-256\",\"x\":\"X\",\"y\":\"Y\",\"alg\":\"RS256\"}")]
    [InlineData("{\"kty\":\"EC\",\"crv\":\"P-256\",\"x\":\"X\",\"y\":\"Y\",\"use\":\"enc\"}")]
    [InlineData("{\"kty\":\"EC\",\"crv\":\"P-256\",\"x\":\"X\",\"y\":\"Y\",\"kid\":\"not-the-thumbprint\"}")]
    [InlineData("{\"kty\":\"EC\",\"crv\":\"P-256\",\"x\":\"AQ\",\"y\":\"Y\"}")]
    [InlineData("[]")]
    public void Strict_parse_rejects_bad_keys(string template)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var jwk = Jwk.FromECDsa(key);
        var json = template.Replace("\"X\"", $"\"{jwk.X}\"").Replace("\"Y\"", $"\"{jwk.Y}\"");

        Should.Throw<PobException>(() => Jwk.Parse(json)).Code.ShouldBe(ErrorCodes.FormatJwk);
    }

    [Fact]
    public void Point_not_on_the_curve_is_rejected()
    {
        var zero = Base64UrlStrict.Encode(new byte[32]);
        var json = $"{{\"kty\":\"EC\",\"crv\":\"P-256\",\"x\":\"{zero}\",\"y\":\"{zero}\"}}";

        Should.Throw<PobException>(() => Jwk.Parse(json).ToECDsa()).Code.ShouldBe(ErrorCodes.FormatJwk);
    }

    [Fact]
    public void Jwks_parses_finds_and_serializes_keys()
    {
        using var a = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var b = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var set = new Jwks([Jwk.FromECDsa(a), Jwk.FromECDsa(b)]);
        var text = Encoding.UTF8.GetString(set.ToCanonicalJson());

        var parsed = Jwks.Parse(text);

        parsed.Keys.Count.ShouldBe(2);
        parsed.Find(Jwk.FromECDsa(b).Kid!).ShouldBe(Jwk.FromECDsa(b));
        parsed.Find("missing").ShouldBeNull();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"keys\":{}}")]
    [InlineData("{\"keys\":[],\"other\":1}")]
    [InlineData("not json")]
    public void Jwks_rejects_bad_documents(string json)
    {
        Should.Throw<PobException>(() => Jwks.Parse(json)).Code.ShouldBeOneOf(ErrorCodes.FormatJwk, ErrorCodes.FormatJson);
    }

    [Fact]
    public void Jwks_rejects_duplicate_kids()
    {
        using var a = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var jwk = Jwk.FromECDsa(a);
        Should.Throw<PobException>(() => new Jwks([jwk, jwk])).Code.ShouldBe(ErrorCodes.FormatJwk);
    }

    [Fact]
    public void Jwk_without_kid_is_found_by_its_thumbprint()
    {
        using var a = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var full = Jwk.FromECDsa(a);
        var bare = full with { Kid = null, Alg = null, Use = null };

        new Jwks([bare]).Find(full.Thumbprint).ShouldBe(bare);
    }
}
