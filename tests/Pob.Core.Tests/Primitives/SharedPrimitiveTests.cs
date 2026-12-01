using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pob.Core.Formats;
using Pob.Core.Json;

namespace Pob.Core.Tests.Primitives;

/// <summary>Encodings that every implementation must accept and refuse alike. The TypeScript tests read the same file.</summary>
public sealed class SharedPrimitiveTests
{
    private static JsonNode Shared => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "primitives.json")))!;

    private static IEnumerable<string> Strings(string name) => Shared[name]!.AsArray().Select(n => n!.GetValue<string>());

    [Fact]
    public void Json_has_the_same_canonical_form()
    {
        foreach (var item in Shared["json"]!.AsArray())
        {
            var text = item!["text"]!.GetValue<string>();
            Encoding.UTF8.GetString(CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(text))).ShouldBe(item["canonical"]!.GetValue<string>(), text);
        }
    }

    [Fact]
    public void Bad_json_is_refused_with_one_message()
    {
        foreach (var text in Strings("bad_json"))
        {
            var ex = Should.Throw<PobException>(() => StrictJson.Parse(text), text);
            ex.Code.ShouldBe(ErrorCodes.FormatJson);
            ex.Message.ShouldBe(text.StartsWith('\uFEFF') ? "JSON must not start with a byte order mark." : "The text is not valid JSON.", text);
        }
        foreach (var text in Strings("json_without_canonical_form"))
        {
            using var parsed = StrictJson.Parse(text);
            parsed.RootElement.ValueKind.ShouldBe(JsonValueKind.Number);
            CanonicalJson.IsCanonical(Encoding.UTF8.GetBytes(text)).ShouldBeFalse();
        }
        byte[][] notUtf8 = [[(byte)'"', 0xC3, 0x28, (byte)'"'], [0xFF], [(byte)'"', 0xED, 0xA0, 0x80, (byte)'"']];
        foreach (var bytes in notUtf8)
        {
            Should.Throw<PobException>(() => StrictJson.Parse(bytes)).Message.ShouldBe("The text is not valid JSON.");
        }
    }

    [Fact]
    public void Timestamps_are_read_alike()
    {
        foreach (var item in Shared["timestamps"]!.AsArray())
        {
            var value = Timestamp.Parse(item!["text"]!.GetValue<string>());
            value.UnixSeconds.ShouldBe(item["unix"]!.GetValue<ulong>(), value.Text);
            (value.LocalDate.DayNumber - new DateOnly(1970, 1, 1).DayNumber).ShouldBe(item["day"]!.GetValue<int>(), value.Text);
        }
        Strings("bad_timestamps").ShouldAllBe(t => !IsTimestamp(t));
    }

    [Fact]
    public void Amounts_and_base64url_are_read_alike()
    {
        Strings("amounts").ShouldAllBe(t => Amount.Parse(t).ToString() == t);
        Strings("bad_amounts").ShouldAllBe(t => !IsAmount(t));
        foreach (var item in Shared["base64url"]!.AsArray())
        {
            Hex.Encode(Base64UrlStrict.Decode(item!["text"]!.GetValue<string>())).ShouldBe(item["hex"]!.GetValue<string>());
        }
        Strings("bad_base64url").ShouldAllBe(t => !IsBase64Url(t));
    }

    private static bool IsTimestamp(string text) => Timestamp.TryParse(text, out _);

    private static bool IsAmount(string text) => Amount.TryParse(text, out _);

    private static bool IsBase64Url(string text) => Base64UrlStrict.TryDecode(text, out _);
}
