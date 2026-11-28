using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Pob.Core.Compact;
using Pob.Core.Json;
using Pob.Core.Keys;

namespace Pob.Core.Tests.Compact;

public class CompactSignatureTests
{
    // RFC 6979 appendix A.2.5, P-256 with SHA-256, message "sample". Its s value is in the high half.
    private const string X = "60fed4ba255a9d31c961eb74c6356d68c049b8923b61fa6ce669622e60f29fb6";
    private const string Y = "7903fe1008b8bc99a41ae9e95628bc64f2f1b20c2d7e9f5177a3c294d4462299";
    private const string R = "efd48b2aacb6a8fd1140dd9cd45e81d69d2c877b56aaf991c34d0ea84eaf3716";
    private const string S = "f7cb1c942d657c41d436c7a1b6e29f65f3e900dbb9aff4064dc4ab2f843acda8";

    private static readonly BigInteger N = BigInteger.Parse(
        "115792089210356248762697446949407573529996955224135760342422259061068512044369",
        CultureInfo.InvariantCulture);

    private static readonly byte[] Sample = "sample"u8.ToArray();

    private static Jwk RfcKey() =>
        new(Base64UrlStrict.Encode(Hex.Decode(X, 32)), Base64UrlStrict.Encode(Hex.Decode(Y, 32)), null, null, null);

    private static string Negate(string s) => Hex.Encode(
        (N - new BigInteger(Hex.Decode(s, 32), isUnsigned: true, isBigEndian: true)).ToByteArray(isUnsigned: true, isBigEndian: true)).PadLeft(64, '0');

    private static CompactSignature Make(string r, string s) =>
        new(SHA256.HashData(Sample), Hex.Decode(r, 32), Hex.Decode(s, 32));

    [Fact]
    public void Rfc6979_signature_verifies_after_low_s_normalization()
    {
        Make(R, Negate(S)).Check(Sample, RfcKey()).ShouldBeNull();
    }

    [Fact]
    public void Rfc6979_high_s_form_is_rejected()
    {
        Make(R, S).Check(Sample, RfcKey()).ShouldBe(ErrorCodes.CompactSignature);
    }

    [Fact]
    public void Signing_always_gives_low_s_and_verifies()
    {
        using var signer = EcdsaSigner.Generate();
        for (var i = 0; i < 64; i++)
        {
            var preimage = Encoding.ASCII.GetBytes($"message {i}");
            var signature = CompactSignature.Sign(preimage, signer);
            var s = new BigInteger(signature.S.Span, isUnsigned: true, isBigEndian: true);
            (s <= N / 2).ShouldBeTrue();
            signature.Check(preimage, signer.PublicKey).ShouldBeNull();
        }
    }

    [Fact]
    public void A_signer_that_returns_high_s_is_normalized()
    {
        using var signer = new FixedSigner(RfcKey(), [.. Hex.Decode(R, 32), .. Hex.Decode(S, 32)]);
        var signature = CompactSignature.Sign(Sample, signer);
        Hex.Encode(signature.S.Span).ShouldBe(Negate(S));
        signature.Check(Sample, RfcKey()).ShouldBeNull();
    }

    [Fact]
    public void A_signer_that_returns_the_wrong_length_is_rejected()
    {
        using var signer = new FixedSigner(RfcKey(), new byte[63]);
        Should.Throw<PobException>(() => CompactSignature.Sign(Sample, signer)).Code.ShouldBe(ErrorCodes.CompactFormat);
    }

    [Fact]
    public void Different_preimage_fails_on_the_digest()
    {
        Make(R, Negate(S)).Check("other"u8, RfcKey()).ShouldBe(ErrorCodes.CompactDigest);
    }

    [Fact]
    public void Wrong_key_fails_on_the_signature()
    {
        using var other = EcdsaSigner.Generate();
        Make(R, Negate(S)).Check(Sample, other.PublicKey).ShouldBe(ErrorCodes.CompactSignature);
    }

    [Fact]
    public void Zero_and_out_of_range_values_are_rejected()
    {
        var zero = new string('0', 64);
        var max = new string('f', 64);
        Make(zero, Negate(S)).Check(Sample, RfcKey()).ShouldBe(ErrorCodes.CompactSignature);
        Make(R, zero).Check(Sample, RfcKey()).ShouldBe(ErrorCodes.CompactSignature);
        Make(max, Negate(S)).Check(Sample, RfcKey()).ShouldBe(ErrorCodes.CompactSignature);
        Make(R, max).Check(Sample, RfcKey()).ShouldBe(ErrorCodes.CompactSignature);
    }

    [Fact]
    public void Json_round_trips()
    {
        var original = Make(R, Negate(S));
        using var doc = StrictJson.Parse(CanonicalJson.Serialize(original.ToJsonNode()));
        var parsed = CompactSignature.Parse(doc.RootElement);
        parsed.Digest.ToArray().ShouldBe(original.Digest.ToArray());
        parsed.Check(Sample, RfcKey()).ShouldBeNull();
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"digest\":\"H\",\"r\":\"H\"}")]
    [InlineData("{\"digest\":\"H\",\"r\":\"H\",\"s\":\"H\",\"v\":\"H\"}")]
    [InlineData("{\"digest\":\"H\",\"r\":\"H\",\"s\":1}")]
    [InlineData("{\"digest\":\"H\",\"r\":\"H\",\"s\":\"AB\"}")]
    [InlineData("{\"digest\":\"H\",\"r\":\"H\",\"s\":\"00\"}")]
    public void Strict_parse_rejects_bad_json(string template)
    {
        using var doc = StrictJson.Parse(template.Replace("\"H\"", $"\"{R}\""));
        Should.Throw<PobException>(() => CompactSignature.Parse(doc.RootElement)).Code.ShouldBe(ErrorCodes.CompactFormat);
    }

    [Fact]
    public void Wrong_length_parts_are_rejected()
    {
        Should.Throw<PobException>(() => new CompactSignature(new byte[31], new byte[32], new byte[32])).Code.ShouldBe(ErrorCodes.CompactFormat);
    }

    private sealed class FixedSigner(Jwk key, byte[] signature) : ISigner
    {
        public Jwk PublicKey => key;

        public byte[] Sign(ReadOnlySpan<byte> data) => signature;

        public void Dispose()
        {
        }
    }
}
