using System.Text.Json;

namespace Pob.Core.Json;

/// <summary>
/// Strict JSON parsing: UTF-8 without a byte order mark, no comments, no trailing commas,
/// no duplicate member names, a single top-level value.
/// </summary>
public static class StrictJson
{
    /// <summary>Maximum nesting depth accepted by PoB parsers.</summary>
    public const int MaxDepth = 64;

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
        try
        {
            return JsonDocument.Parse(utf8, Options);
        }
        catch (JsonException ex)
        {
            throw new PobException(ErrorCodes.FormatJson, $"Invalid JSON: {ex.Message}", ex);
        }
        catch (ArgumentException ex)
        {
            throw new PobException(ErrorCodes.FormatJson, $"Invalid JSON: {ex.Message}", ex);
        }
    }

    /// <summary>Parses a JSON string strictly.</summary>
    public static JsonDocument Parse(string json) => Parse(System.Text.Encoding.UTF8.GetBytes(json));
}
