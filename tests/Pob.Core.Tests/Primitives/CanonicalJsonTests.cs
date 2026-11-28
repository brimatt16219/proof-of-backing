using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Pob.Core.Json;

namespace Pob.Core.Tests.Primitives;

/// <summary>
/// Known-answer tests from RFC 8785 (JSON Canonicalization Scheme).
/// </summary>
public class CanonicalJsonTests
{
    private static string Canon(string json) => Encoding.UTF8.GetString(CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void Rfc8785_section_3_2_2_example()
    {
        const string input = """
            {
              "numbers": [333333333.33333329, 1E30, 4.50, 2e-3, 0.000000000000000000000000001],
              "string": "\u20ac$\u000F\u000aA'\u0042\u0022\u005c\\\"\/",
              "literals": [null, true, false]
            }
            """;
        const string expected = "{\"literals\":[null,true,false],\"numbers\":[333333333.3333333,1e+30,4.5,0.002,1e-27],\"string\":\"\u20ac$\\u000f\\nA'B\\\"\\\\\\\\\\\"/\"}";

        Canon(input).ShouldBe(expected);
    }

    [Fact]
    public void Rfc8785_section_3_2_3_sorts_by_utf16_code_units()
    {
        const string input = """
            {
              "\u20ac": "Euro Sign",
              "\r": "Carriage Return",
              "\ufb33": "Hebrew Letter Dalet With Dagesh",
              "1": "One",
              "\ud83d\ude00": "Emoji: Grinning Face",
              "\u0080": "Control",
              "\u00f6": "Latin Small Letter O With Diaeresis"
            }
            """;

        using var doc = JsonDocument.Parse(Canon(input));
        doc.RootElement.EnumerateObject().Select(p => p.Value.GetString()).ShouldBe(
        [
            "Carriage Return",
            "One",
            "Control",
            "Latin Small Letter O With Diaeresis",
            "Euro Sign",
            "Emoji: Grinning Face",
            "Hebrew Letter Dalet With Dagesh",
        ]);
    }

    [Theory]
    [InlineData(0x0000000000000000UL, "0")]
    [InlineData(0x8000000000000000UL, "0")]
    [InlineData(0x0000000000000001UL, "5e-324")]
    [InlineData(0x8000000000000001UL, "-5e-324")]
    [InlineData(0x7fefffffffffffffUL, "1.7976931348623157e+308")]
    [InlineData(0xffefffffffffffffUL, "-1.7976931348623157e+308")]
    [InlineData(0x4340000000000000UL, "9007199254740992")]
    [InlineData(0xc340000000000000UL, "-9007199254740992")]
    [InlineData(0x4430000000000000UL, "295147905179352830000")]
    [InlineData(0x44b52d02c7e14af5UL, "9.999999999999997e+22")]
    [InlineData(0x44b52d02c7e14af6UL, "1e+23")]
    [InlineData(0x44b52d02c7e14af7UL, "1.0000000000000001e+23")]
    [InlineData(0x444b1ae4d6e2ef4eUL, "999999999999999700000")]
    [InlineData(0x444b1ae4d6e2ef4fUL, "999999999999999900000")]
    [InlineData(0x444b1ae4d6e2ef50UL, "1e+21")]
    [InlineData(0x3eb0c6f7a0b5ed8cUL, "9.999999999999997e-7")]
    [InlineData(0x3eb0c6f7a0b5ed8dUL, "0.000001")]
    [InlineData(0x41b3de4355555553UL, "333333333.3333332")]
    [InlineData(0x41b3de4355555554UL, "333333333.33333325")]
    [InlineData(0x41b3de4355555555UL, "333333333.3333333")]
    [InlineData(0x41b3de4355555556UL, "333333333.3333334")]
    [InlineData(0x41b3de4355555557UL, "333333333.33333343")]
    [InlineData(0xbecbf647612f3696UL, "-0.0000033333333333333333")]
    [InlineData(0x43143ff3c1cb0959UL, "1424953923781206.2")]
    public void Rfc8785_appendix_b_number_serialization(ulong bits, string expected)
    {
        EcmaNumber.Format(BitConverter.UInt64BitsToDouble(bits)).ShouldBe(expected);
    }

    [Theory]
    [InlineData(0x7fffffffffffffffUL)]
    [InlineData(0x7ff0000000000000UL)]
    [InlineData(0xfff0000000000000UL)]
    public void Rfc8785_appendix_b_nan_and_infinity_are_errors(ulong bits)
    {
        Should.Throw<PobException>(() => EcmaNumber.Format(BitConverter.UInt64BitsToDouble(bits))).Code.ShouldBe(ErrorCodes.FormatJson);
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData("-0", "0")]
    [InlineData("65536", "65536")]
    [InlineData("412", "412")]
    [InlineData("10000", "10000")]
    [InlineData("1.0", "1")]
    [InlineData("1e2", "100")]
    public void Integers_used_by_pob_serialize_exactly(string input, string expected)
    {
        Canon(input).ShouldBe(expected);
    }

    [Theory]
    [InlineData("\"\\u0008\\u0009\\u000a\\u000c\\u000d\"", "\"\\b\\t\\n\\f\\r\"")]
    [InlineData("\"\\u0001\\u001f\"", "\"\\u0001\\u001f\"")]
    [InlineData("\"\\u007f\\u00e9\"", "\"\u007f\u00e9\"")]
    [InlineData("\"a\\/b\"", "\"a/b\"")]
    [InlineData("\"<>&'\"", "\"<>&'\"")]
    public void Strings_escape_only_what_rfc8785_requires(string input, string expected)
    {
        Canon(input).ShouldBe(expected);
    }

    [Fact]
    public void Whitespace_and_nesting_are_normalized()
    {
        Canon(" { \"b\" : [ 1 , { \"d\" : true , \"c\" : null } ] , \"a\" : \"x\" } ").ShouldBe("{\"a\":\"x\",\"b\":[1,{\"c\":null,\"d\":true}]}");
    }

    [Theory]
    [InlineData("{\"a\":1,\"a\":2}")]
    [InlineData("{\"a\":1,}")]
    [InlineData("[1,]")]
    [InlineData("{\"a\":1} // c")]
    [InlineData("\"\\ud800\"")]
    [InlineData("\"\\udc00x\"")]
    [InlineData("1e400")]
    [InlineData("NaN")]
    [InlineData("")]
    [InlineData("{} {}")]
    public void Invalid_or_non_i_json_input_is_rejected(string input)
    {
        Should.Throw<PobException>(() => Canon(input)).Code.ShouldBe(ErrorCodes.FormatJson);
    }

    [Fact]
    public void Byte_order_mark_is_rejected()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}' };
        Should.Throw<PobException>(() => CanonicalJson.Canonicalize(bytes)).Code.ShouldBe(ErrorCodes.FormatJson);
    }

    [Fact]
    public void Invalid_utf8_is_rejected()
    {
        var bytes = new byte[] { (byte)'"', 0xC3, (byte)'"' };
        Should.Throw<PobException>(() => CanonicalJson.Canonicalize(bytes)).Code.ShouldBe(ErrorCodes.FormatJson);
    }

    [Fact]
    public void Is_canonical_detects_reordering_and_whitespace()
    {
        CanonicalJson.IsCanonical("{\"a\":1,\"b\":2}"u8).ShouldBeTrue();
        CanonicalJson.IsCanonical("{\"b\":2,\"a\":1}"u8).ShouldBeFalse();
        CanonicalJson.IsCanonical("{\"a\": 1}"u8).ShouldBeFalse();
        CanonicalJson.IsCanonical("{\"a\":1,\"a\":1}"u8).ShouldBeFalse();
        CanonicalJson.IsCanonical("{"u8).ShouldBeFalse();
    }

    [Fact]
    public void Serialize_writes_a_node_tree_canonically()
    {
        var node = new JsonObject
        {
            ["z"] = "last",
            ["a"] = new JsonArray(1, "two", null, true),
        };
        Encoding.UTF8.GetString(CanonicalJson.Serialize(node)).ShouldBe("{\"a\":[1,\"two\",null,true],\"z\":\"last\"}");
    }

    [Property]
    public bool Canonicalize_parse_canonicalize_is_idempotent(string[] keys, int[] numbers, bool flag)
    {
        var obj = new JsonObject();
        foreach (var key in (keys ?? []).Where(k => k is not null).Select(Clean).Distinct(StringComparer.Ordinal))
        {
            obj[key] = new JsonArray([.. (numbers ?? []).Select(n => (JsonNode?)n)]);
        }
        obj["flag"] = flag;
        var once = CanonicalJson.Serialize(obj);
        var twice = CanonicalJson.Canonicalize(once);
        return once.AsSpan().SequenceEqual(twice) && CanonicalJson.IsCanonical(once);
    }

    [Property]
    public Property Number_format_round_trips_every_finite_double()
    {
        var gen = ArbMap.Default.GeneratorFor<long>().Select(BitConverter.Int64BitsToDouble).Where(double.IsFinite);
        return Prop.ForAll(gen.ToArbitrary(), d =>
        {
            var text = EcmaNumber.Format(d);
            var back = double.Parse(text, CultureInfo.InvariantCulture);
            return back.Equals(d == 0 ? 0.0 : d);
        });
    }

    private static string Clean(string s)
    {
        var chars = s.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (char.IsSurrogate(chars[i]))
            {
                var paired = char.IsHighSurrogate(chars[i]) && i + 1 < chars.Length && char.IsLowSurrogate(chars[i + 1]);
                if (paired)
                {
                    i++;
                }
                else
                {
                    chars[i] = 'x';
                }
            }
        }
        return new string(chars) + "_k";
    }
}
