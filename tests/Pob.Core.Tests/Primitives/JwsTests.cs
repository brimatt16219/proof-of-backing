using System.Security.Cryptography;
using System.Text;
using Pob.Core.Jws;
using Pob.Core.Keys;

namespace Pob.Core.Tests.Primitives;

/// <summary>
/// ES256 JWS compact serialization (RFC 7515) and the strict PoB profile on top of it.
/// </summary>
public class JwsTests
{
    private const string Rfc7515A3Jws =
        "eyJhbGciOiJFUzI1NiJ9" +
        ".eyJpc3MiOiJqb2UiLA0KICJleHAiOjEzMDA4MTkzODAsDQogImh0dHA6Ly9leGFtcGxlLmNvbS9pc19yb290Ijp0cnVlfQ" +
        ".DtEhU3ljbEg8L38VWAfUAqOyKAM6-Xx-F4GawxaepmXFCgfTjDxw5djxLa8ISlSApmWQxfKTUJqPP3-Kg6NU1Q";

    private static ECDsa Rfc7515A3Key() => ECDsa.Create(new ECParameters
    {
        Curve = ECCurve.NamedCurves.nistP256,
        Q = new ECPoint
        {
            X = Base64UrlStrict.Decode("f83OJ3D2xF1Bg8vub9tLe1gHMzV76e8Tus9uPHvRVEU"),
            Y = Base64UrlStrict.Decode("x_FEzRu9m36HLN_tue659LNpXW6pCyStikYjKIWI5a0"),
        },
    });

    private static readonly byte[] Payload = "{\"a\":\"1\",\"typ\":\"pob.test\",\"v\":\"pob/0.1\"}"u8.ToArray();

    [Fact]
    public void Rfc7515_appendix_a3_es256_example_verifies()
    {
        using var key = Rfc7515A3Key();
        var parts = JwsCompact.Parse(Rfc7515A3Jws);

        Encoding.UTF8.GetString(parts.HeaderBytes).ShouldBe("{\"alg\":\"ES256\"}");
        JwsCompact.VerifyEs256(parts, key).ShouldBeTrue();
    }

    [Fact]
    public void Rfc7515_appendix_a3_fails_after_any_signature_change()
    {
        using var key = Rfc7515A3Key();
        var parts = JwsCompact.Parse(Rfc7515A3Jws);
        var sig = parts.Signature.ToArray();
        sig[10] ^= 1;

        JwsCompact.VerifyEs256(parts with { Signature = sig }, key).ShouldBeFalse();
    }

    [Fact]
    public void Rfc7515_appendix_a3_fails_with_another_key()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        JwsCompact.VerifyEs256(JwsCompact.Parse(Rfc7515A3Jws), other).ShouldBeFalse();
    }

    [Theory]
    [InlineData("a.b")]
    [InlineData("a.b.c.d")]
    [InlineData("eyJhbGciOiJFUzI1NiJ9..AQ")]
    [InlineData("eyJhbGciOiJFUzI1NiJ9.e30=.AQ")]
    [InlineData(".e30.AQ")]
    public void Malformed_compact_strings_are_rejected(string compact)
    {
        Should.Throw<PobException>(() => JwsCompact.Parse(compact)).Code.ShouldBe(ErrorCodes.JwsFormat);
    }

    [Fact]
    public void Sign_then_verify_round_trips_with_canonical_header()
    {
        using var signer = EcdsaSigner.Generate();
        var jws = PobJws.Sign("pob-test+jws", Payload, signer);

        var parts = JwsCompact.Parse(jws);
        Encoding.UTF8.GetString(parts.HeaderBytes).ShouldBe($"{{\"alg\":\"ES256\",\"kid\":\"{signer.PublicKey.Kid}\",\"typ\":\"pob-test+jws\"}}");

        var result = PobJws.Verify(jws, "pob-test+jws", new Jwks([signer.PublicKey]));
        result.IsValid.ShouldBeTrue(result.Detail);
        result.Payload.ShouldBe(Payload);
        result.Kid.ShouldBe(signer.PublicKey.Kid);
    }

    [Fact]
    public void Signatures_are_64_byte_ieee_p1363()
    {
        using var signer = EcdsaSigner.Generate();
        JwsCompact.Parse(PobJws.Sign("pob-test+jws", Payload, signer)).Signature.Length.ShouldBe(64);
    }

    [Fact]
    public void Sign_refuses_a_non_canonical_payload()
    {
        using var signer = EcdsaSigner.Generate();
        Should.Throw<PobException>(() => PobJws.Sign("pob-test+jws", "{\"b\":1,\"a\":2}"u8.ToArray(), signer)).Code.ShouldBe(ErrorCodes.FormatCanonical);
    }

    [Fact]
    public void Unknown_kid_fails_with_jws_kid()
    {
        using var signer = EcdsaSigner.Generate();
        using var other = EcdsaSigner.Generate();
        var jws = PobJws.Sign("pob-test+jws", Payload, signer);

        var result = PobJws.Verify(jws, "pob-test+jws", new Jwks([other.PublicKey]));

        result.IsValid.ShouldBeFalse();
        result.FailureCode.ShouldBe(ErrorCodes.JwsKid);
    }

    [Fact]
    public void Wrong_typ_fails_with_jws_header()
    {
        using var signer = EcdsaSigner.Generate();
        var jws = PobJws.Sign("pob-test+jws", Payload, signer);

        PobJws.Verify(jws, "pob-statement+jws", new Jwks([signer.PublicKey])).FailureCode.ShouldBe(ErrorCodes.JwsHeader);
    }

    [Fact]
    public void Tampered_payload_fails_with_jws_signature()
    {
        using var signer = EcdsaSigner.Generate();
        var jws = PobJws.Sign("pob-test+jws", Payload, signer);
        var segments = jws.Split('.');
        var tampered = $"{segments[0]}.{Base64UrlStrict.Encode("{\"a\":\"2\",\"typ\":\"pob.test\",\"v\":\"pob/0.1\"}"u8)}.{segments[2]}";

        PobJws.Verify(tampered, "pob-test+jws", new Jwks([signer.PublicKey])).FailureCode.ShouldBe(ErrorCodes.JwsSignature);
    }

    [Theory]
    [InlineData("{\"alg\":\"none\",\"kid\":\"K\",\"typ\":\"pob-test+jws\"}")]
    [InlineData("{\"alg\":\"ES384\",\"kid\":\"K\",\"typ\":\"pob-test+jws\"}")]
    [InlineData("{\"alg\":\"ES256\",\"typ\":\"pob-test+jws\"}")]
    [InlineData("{\"alg\":\"ES256\",\"kid\":\"K\",\"typ\":\"pob-test+jws\",\"crit\":[\"x\"]}")]
    [InlineData("{\"kid\":\"K\",\"alg\":\"ES256\",\"typ\":\"pob-test+jws\"}")]
    [InlineData("{\"alg\":\"ES256\",\"kid\":\"K\",\"typ\":1}")]
    public void Headers_outside_the_pob_profile_fail_with_jws_header(string headerTemplate)
    {
        using var signer = EcdsaSigner.Generate();
        var header = Encoding.UTF8.GetBytes(headerTemplate.Replace("\"K\"", $"\"{signer.PublicKey.Kid}\""));
        var signingInput = $"{Base64UrlStrict.Encode(header)}.{Base64UrlStrict.Encode(Payload)}";
        var sig = signer.Sign(Encoding.ASCII.GetBytes(signingInput));
        var jws = $"{signingInput}.{Base64UrlStrict.Encode(sig)}";

        PobJws.Verify(jws, "pob-test+jws", new Jwks([signer.PublicKey])).FailureCode.ShouldBe(ErrorCodes.JwsHeader);
    }

    [Fact]
    public void Validly_signed_non_canonical_payload_fails_with_format_canonical()
    {
        using var signer = EcdsaSigner.Generate();
        var header = Encoding.UTF8.GetBytes($"{{\"alg\":\"ES256\",\"kid\":\"{signer.PublicKey.Kid}\",\"typ\":\"pob-test+jws\"}}");
        var signingInput = $"{Base64UrlStrict.Encode(header)}.{Base64UrlStrict.Encode("{ \"a\": \"1\" }"u8)}";
        var jws = $"{signingInput}.{Base64UrlStrict.Encode(signer.Sign(Encoding.ASCII.GetBytes(signingInput)))}";

        PobJws.Verify(jws, "pob-test+jws", new Jwks([signer.PublicKey])).FailureCode.ShouldBe(ErrorCodes.FormatCanonical);
    }

    [Fact]
    public void Garbage_input_fails_with_jws_format()
    {
        using var signer = EcdsaSigner.Generate();
        PobJws.Verify("garbage", "pob-test+jws", new Jwks([signer.PublicKey])).FailureCode.ShouldBe(ErrorCodes.JwsFormat);
    }

    [Fact]
    public void Wrong_signature_length_fails_with_jws_signature()
    {
        using var signer = EcdsaSigner.Generate();
        var jws = PobJws.Sign("pob-test+jws", Payload, signer);
        var cut = jws[..jws.LastIndexOf('.')] + "." + Base64UrlStrict.Encode(new byte[63]);

        PobJws.Verify(cut, "pob-test+jws", new Jwks([signer.PublicKey])).FailureCode.ShouldBe(ErrorCodes.JwsSignature);
    }
}
