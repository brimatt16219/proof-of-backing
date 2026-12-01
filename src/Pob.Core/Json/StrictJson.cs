using System.Text.Json;
using System.Text.Unicode;

namespace Pob.Core.Json;

/// <summary>
/// Strict JSON parsing: UTF-8 without a byte order mark, no comments, no trailing commas,
/// no duplicate member names, no lone surrogates, a single top-level value.
/// </summary>
public static class StrictJson
{
    /// <summary>Maximum nesting depth accepted by PoB parsers.</summary>
    public const int MaxDepth = 64;

    /// <summary>The same in every implementation, because reports carry it.</summary>
    private const string InvalidMessage = "The text is not valid JSON.";

    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = MaxDepth,
        AllowDuplicateProperties = false,
    };

    /// <summary>Parses UTF-8 JSON strictly.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatJson"/> for any violation.</exception>
    public static JsonDocument Parse(ReadOnlyMemory<byte> utf8)
    {
        if (utf8.Span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            throw new PobException(ErrorCodes.FormatJson, "JSON must not start with a byte order mark.");
        }
        if (!Utf8.IsValid(utf8.Span))
        {
            throw new PobException(ErrorCodes.FormatJson, InvalidMessage);
        }
        JsonDocument? document = null;
        try
        {
            document = JsonDocument.Parse(utf8, Options);
            // Only an escape can make a string that is not valid UTF-16, so most documents need no walk.
            if (utf8.Span.IndexOf("\\u"u8) >= 0)
            {
                RequireUtf16(document.RootElement);
            }
            return document;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            document?.Dispose();
            throw new PobException(ErrorCodes.FormatJson, InvalidMessage, ex);
        }
    }

    /// <summary>Reads every name and string, which throws for a lone surrogate.</summary>
    private static void RequireUtf16(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    _ = property.Name;
                    RequireUtf16(property.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    RequireUtf16(item);
                }
                break;
            case JsonValueKind.String:
                _ = element.GetString();
                break;
        }
    }

    /// <summary>Parses a JSON string strictly.</summary>
    public static JsonDocument Parse(string json) => Parse(System.Text.Encoding.UTF8.GetBytes(json));
}
