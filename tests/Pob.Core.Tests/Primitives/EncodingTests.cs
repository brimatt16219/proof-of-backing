namespace Pob.Core.Tests.Primitives;

public class EncodingTests
{
    [Fact]
    public void Hex_round_trips_lowercase()
    {
        var bytes = new byte[] { 0x00, 0xab, 0xff };
        Hex.Encode(bytes).ShouldBe("00abff");
        Hex.Decode("00abff", 3).ShouldBe(bytes);
    }

    [Theory]
    [InlineData("00ABFF")]
    [InlineData("00abf")]
    [InlineData("00abfg")]
    [InlineData("00abff00")]
    public void Hex_decode_rejects_uppercase_bad_digits_and_wrong_length(string text)
    {
        Should.Throw<PobException>(() => Hex.Decode(text, 3)).Code.ShouldBe(ErrorCodes.FormatHex);
    }

    [Fact]
    public void Base64url_round_trips_without_padding()
    {
        var bytes = new byte[] { 0xfb, 0xff, 0xbf };
        Base64UrlStrict.Encode(bytes).ShouldBe("-_-_");
        Base64UrlStrict.Decode("-_-_").ShouldBe(bytes);
        Base64UrlStrict.Encode([1]).ShouldBe("AQ");
    }

    [Theory]
    [InlineData("AQ==")]
    [InlineData("+/+/")]
    [InlineData("AR")]
    [InlineData("A")]
    [InlineData("AQ AQ")]
    public void Base64url_decode_rejects_padding_wrong_alphabet_and_non_canonical_bits(string text)
    {
        Should.Throw<PobException>(() => Base64UrlStrict.Decode(text)).Code.ShouldBe(ErrorCodes.FormatBase64Url);
    }
}
