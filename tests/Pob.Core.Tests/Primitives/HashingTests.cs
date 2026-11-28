using System.Security.Cryptography;
using System.Text;
using Pob.Core.Crypto;

namespace Pob.Core.Tests.Primitives;

/// <summary>
/// SHA-256 (FIPS 180-4), HMAC-SHA-256 (RFC 4231) and HKDF-SHA-256 (RFC 5869) known-answer tests,
/// plus the tagged, length-prefixed hash inputs from spec section 3.
/// </summary>
public class HashingTests
{
    private static byte[] H(string hex) => Convert.FromHexString(hex);

    private static byte[] Range(int from, int toInclusive) => [.. Enumerable.Range(from, toInclusive - from + 1).Select(i => (byte)i)];

    [Theory]
    [InlineData("", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
    [InlineData("abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [InlineData("abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq", "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1")]
    public void Sha256_known_answers(string message, string expected)
    {
        CryptoPrimitives.Sha256(Encoding.ASCII.GetBytes(message)).ShouldBe(H(expected));
    }

    [Fact]
    public void Hmac_sha256_rfc4231_case_1()
    {
        var key = Enumerable.Repeat((byte)0x0b, 20).ToArray();
        CryptoPrimitives.HmacSha256(key, "Hi There"u8).ShouldBe(H("b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7"));
    }

    [Fact]
    public void Hmac_sha256_rfc4231_case_2()
    {
        CryptoPrimitives.HmacSha256("Jefe"u8.ToArray(), "what do ya want for nothing?"u8)
            .ShouldBe(H("5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843"));
    }

    [Fact]
    public void Hkdf_sha256_rfc5869_case_1()
    {
        var ikm = Enumerable.Repeat((byte)0x0b, 22).ToArray();
        var salt = Range(0x00, 0x0c);
        var info = Range(0xf0, 0xf9);

        HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt).ShouldBe(H("077709362c2e32df0ddc3f0dc47bba6390b6c73bb50f9c3122ec844ad7c2b3e5"));
        CryptoPrimitives.HkdfSha256(ikm, salt, info, 42)
            .ShouldBe(H("3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf34007208d5b887185865"));
    }

    [Fact]
    public void Hkdf_sha256_rfc5869_case_2()
    {
        CryptoPrimitives.HkdfSha256(Range(0x00, 0x4f), Range(0x60, 0xaf), Range(0xb0, 0xff), 82).ShouldBe(H(
            "b11e398dc80327a1c8e7f78c596a49344f012eda2d4efad8a050cc4c19afa97c" +
            "59045a99cac7827271cb41c65e590e09da3275600c2f09b8367793a9aca3db71" +
            "cc30c58179ec3e87c14c01d5c1f3434f1d87"));
    }

    [Fact]
    public void Hkdf_sha256_rfc5869_case_3()
    {
        var ikm = Enumerable.Repeat((byte)0x0b, 22).ToArray();
        CryptoPrimitives.HkdfSha256(ikm, [], [], 42)
            .ShouldBe(H("8da4e775a563c18f715f802a063c5a31b8a11f5c5ee1879ec3454e5f3c738d2d9d201395faa4b61a96c8"));
    }

    [Fact]
    public void Tagged_input_starts_with_tag_and_zero_byte()
    {
        var bytes = new TaggedInput(DomainTags.Node).ToArray();
        bytes.ShouldBe([.. "pob/0.1/node"u8.ToArray(), (byte)0]);
    }

    [Fact]
    public void Length_prefix_is_four_byte_big_endian_then_utf8()
    {
        var bytes = new TaggedInput(DomainTags.Account).AppendLp("abé").ToArray();
        var expected = new List<byte>("pob/0.1/acct"u8.ToArray()) { 0, 0, 0, 0, 4, (byte)'a', (byte)'b', 0xC3, 0xA9 };
        bytes.ShouldBe(expected.ToArray());
    }

    [Fact]
    public void Appends_raw_bytes_and_u64be()
    {
        var bytes = new TaggedInput(DomainTags.Leaf).Append([9, 8]).AppendU64(new Amount(258)).ToArray();
        bytes.ShouldBe([.. "pob/0.1/leaf"u8.ToArray(), 0, 9, 8, 0, 0, 0, 0, 0, 0, 1, 2]);
    }

    [Fact]
    public void Lp_rejects_strings_with_lone_surrogates()
    {
        Should.Throw<PobException>(() => new TaggedInput(DomainTags.Account).AppendLp("a\ud800")).Code.ShouldBe(ErrorCodes.FormatJson);
    }

    [Fact]
    public void Tagged_sha256_and_hmac_hash_the_built_bytes()
    {
        var input = new TaggedInput(DomainTags.Salt).AppendLp("p").AppendLp("d");
        var raw = input.ToArray();
        var key = new byte[32];

        input.Sha256().ShouldBe(SHA256.HashData(raw));
        input.HmacSha256(key).ShouldBe(HMACSHA256.HashData(key, raw));
    }

    [Fact]
    public void Domain_tags_match_the_spec()
    {
        DomainTags.Account.ShouldBe("pob/0.1/acct");
        DomainTags.Salt.ShouldBe("pob/0.1/salt");
        DomainTags.Leaf.ShouldBe("pob/0.1/leaf");
        DomainTags.Pad.ShouldBe("pob/0.1/pad");
        DomainTags.Node.ShouldBe("pob/0.1/node");
        DomainTags.Attestation.ShouldBe("pob/0.1/attest");
        DomainTags.Statement.ShouldBe("pob/0.1/stmt");
    }
}
