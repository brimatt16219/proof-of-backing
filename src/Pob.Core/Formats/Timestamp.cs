using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Pob.Core.Formats;

/// <summary>
/// An RFC 3339 timestamp with whole seconds and an offset. The original text is kept because it is hashed as written.
/// </summary>
public sealed partial record Timestamp
{
    private Timestamp(string text, DateTimeOffset value)
    {
        Text = text;
        Value = value;
    }

    /// <summary>The exact text.</summary>
    public string Text { get; }

    /// <summary>The instant and offset.</summary>
    public DateTimeOffset Value { get; }

    /// <summary>Unix seconds.</summary>
    public ulong UnixSeconds => (ulong)Value.ToUnixTimeSeconds();

    /// <summary>The calendar date in the written offset.</summary>
    public DateOnly LocalDate => DateOnly.FromDateTime(Value.DateTime);

    /// <summary>Formats an instant, dropping any fraction of a second.</summary>
    public static Timestamp From(DateTimeOffset value) =>
        Parse(value.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture));

    /// <summary>Parses strictly.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatTimestamp"/>.</exception>
    public static Timestamp Parse(string text) =>
        TryParse(text, out var value)
            ? value
            : throw new PobException(ErrorCodes.FormatTimestamp, "Expected an RFC 3339 timestamp with whole seconds and an offset, from 1970 on.");

    /// <summary>Tries to parse strictly. Fractions, lowercase letters and the unknown offset -00:00 are rejected.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out Timestamp? timestamp)
    {
        timestamp = null;
        if (text is null || !Shape().IsMatch(text) || text.EndsWith("-00:00", StringComparison.Ordinal))
        {
            return false;
        }
        var normal = text.EndsWith('Z') ? text[..^1] + "+00:00" : text;
        if (!DateTimeOffset.TryParseExact(normal, "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
            || value.ToUnixTimeSeconds() < 0)
        {
            return false;
        }
        timestamp = new Timestamp(text, value);
        return true;
    }

    /// <inheritdoc />
    public override string ToString() => Text;

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(Z|[+-][0-9]{2}:[0-9]{2})\z")]
    private static partial Regex Shape();
}
