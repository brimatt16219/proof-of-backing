using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pob.Core.Compact;
using Pob.Core.Json;

namespace Pob.Core.Formats;

/// <summary>
/// Reads one JSON object strictly: every member must be read exactly as its type requires, and <see cref="End"/> rejects the rest.
/// </summary>
internal sealed partial class ObjectReader
{
    /// <summary>The largest integer every JSON implementation reads exactly.</summary>
    public const long MaxSafeInteger = (1L << 53) - 1;

    private readonly string _path;
    private readonly Dictionary<string, JsonElement> _members = new(StringComparer.Ordinal);

    public ObjectReader(JsonElement element, string path)
    {
        _path = path;
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Fail(string.Empty, "must be an object");
        }
        foreach (var property in element.EnumerateObject())
        {
            if (!_members.TryAdd(property.Name, property.Value))
            {
                throw Fail(property.Name, "appears more than once");
            }
        }
    }

    /// <summary>Parses bytes, checks <c>v</c> and <c>typ</c>, reads the rest and rejects unknown members.</summary>
    public static T ParseDocument<T>(ReadOnlyMemory<byte> utf8, string typ, Func<ObjectReader, T> read)
    {
        using var doc = StrictJson.Parse(utf8);
        var reader = new ObjectReader(doc.RootElement, typ);
        reader.Constant("v", ProtocolVersion.Current);
        reader.Constant("typ", typ);
        return reader.Finish(read);
    }

    public T Finish<T>(Func<ObjectReader, T> read)
    {
        var value = read(this);
        End();
        return value;
    }

    public void End()
    {
        if (_members.Count > 0)
        {
            throw Fail(_members.Keys.Order(StringComparer.Ordinal).First(), "is not allowed");
        }
    }

    public bool Has(string name) => _members.ContainsKey(name);

    public JsonElement Take(string name) =>
        _members.Remove(name, out var value) ? value : throw Fail(name, "is required");

    /// <summary>Reads a string, or returns null when the member is JSON null.</summary>
    public T? Nullable<T>(string name, Func<string, T> read)
        where T : class
    {
        if (_members.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Null)
        {
            _members.Remove(name);
            return null;
        }
        return read(name);
    }

    public string String(string name) => AsString(Take(name), name);

    public string AsString(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw Fail(name, "must be a string");
        }
        try
        {
            return value.GetString()!;
        }
        catch (InvalidOperationException ex)
        {
            throw new PobException(ErrorCodes.FormatSchema, $"{_path}.{name} is not valid UTF-16.", ex);
        }
    }

    public void Constant(string name, string expected)
    {
        if (String(name) != expected)
        {
            throw Fail(name, $"must be \"{expected}\"");
        }
    }

    public string OneOf(string name, params ReadOnlySpan<string> allowed)
    {
        var value = String(name);
        return allowed.Contains(value) ? value : throw Fail(name, "has an unknown value");
    }

    /// <summary>Text without control characters, counted in Unicode code points.</summary>
    public string Text(string name, int min, int max)
    {
        var value = String(name);
        var length = value.EnumerateRunes().Count();
        return length >= min && length <= max && !value.Any(char.IsControl)
            ? value
            : throw Fail(name, $"must be {min} to {max} characters without control characters");
    }

    public string Id(string name) => AsId(String(name), name);

    public string AsId(string value, string name) =>
        IdShape().IsMatch(value) ? value : throw Fail(name, "must be 1 to 64 letters, digits, dots, underscores or hyphens, starting with a letter or digit");

    public string Currency(string name)
    {
        var value = String(name);
        return CurrencyShape().IsMatch(value) ? value : throw Fail(name, "must be a three-letter currency code");
    }

    public Amount Amount(string name)
    {
        var value = String(name);
        return Core.Amount.TryParse(value, out var amount) ? amount : throw Fail(name, "must be a canonical amount string");
    }

    /// <summary>Lowercase hex of the given number of bytes.</summary>
    public string HexText(string name, int bytes = 32)
    {
        var value = String(name);
        return Hex.TryDecode(value, bytes, out _) ? value : throw Fail(name, $"must be {bytes * 2} lowercase hex characters");
    }

    /// <summary>A JWK thumbprint.</summary>
    public string Kid(string name)
    {
        var value = String(name);
        return Base64UrlStrict.TryDecode(value, out var bytes) && bytes.Length == 32 ? value : throw Fail(name, "must be a JWK thumbprint");
    }

    /// <summary>Canonical base64url with at least <paramref name="min"/> and at most <paramref name="max"/> bytes.</summary>
    public byte[] Base64Url(string name, int min, int max)
    {
        return Base64UrlStrict.TryDecode(String(name), out var bytes) && bytes.Length >= min && bytes.Length <= max
            ? bytes
            : throw Fail(name, "must be canonical base64url of the right length");
    }

    public Timestamp Time(string name)
    {
        return Timestamp.TryParse(String(name), out var value) ? value : throw Fail(name, "must be an RFC 3339 timestamp with whole seconds and an offset");
    }

    public bool Boolean(string name)
    {
        var value = Take(name);
        return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw Fail(name, "must be true or false");
    }

    /// <summary>An integer written as plain digits.</summary>
    public long Integer(string name, long min = 0, long max = MaxSafeInteger)
    {
        var value = Take(name);
        return value.ValueKind == JsonValueKind.Number
            && IntegerShape().IsMatch(value.GetRawText())
            && long.TryParse(value.GetRawText(), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && number >= min && number <= max
                ? number
                : throw Fail(name, $"must be an integer from {min} to {max}");
    }

    /// <summary>An integer, or null when the member is JSON null.</summary>
    public long? NullableInteger(string name)
    {
        if (_members.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Null)
        {
            _members.Remove(name);
            return null;
        }
        return Integer(name);
    }

    /// <summary>A power of two from 1 to the largest tree size.</summary>
    public int TreeSize(string name)
    {
        var value = Integer(name, 1, Tree.MerkleSumTree.MaxTreeSize);
        return (value & (value - 1)) == 0 ? (int)value : throw Fail(name, "must be a power of two");
    }

    public T Object<T>(string name, Func<ObjectReader, T> read) => new ObjectReader(Take(name), $"{_path}.{name}").Finish(read);

    public T[] Array<T>(string name, int min, int max, Func<JsonElement, string, T> read)
    {
        var value = Take(name);
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() < min || value.GetArrayLength() > max)
        {
            throw Fail(name, $"must be an array of {min} to {max} items");
        }
        return [.. value.EnumerateArray().Select((item, i) => read(item, $"{name}[{i}]"))];
    }

    public T[] Objects<T>(string name, int min, int max, Func<ObjectReader, T> read) =>
        Array(name, min, max, (item, path) => new ObjectReader(item, $"{_path}.{path}").Finish(read));

    public string[] Strings(string name, int min, int max, Func<string, string, string> check) =>
        Array(name, min, max, (item, path) => check(AsString(item, path), path));

    /// <summary>A JWS compact string. Only its shape is checked here.</summary>
    public string AsJws(string value, string name) =>
        JwsShape().IsMatch(value) ? value : throw Fail(name, "must be a JWS compact string");

    public CompactSignature Compact(string name) => Wrap(name, () => CompactSignature.Parse(Take(name)));

    /// <summary>Runs a parser from another layer and reports its failure as a schema error at this member.</summary>
    public T Wrap<T>(string name, Func<T> parse)
    {
        try
        {
            return parse();
        }
        catch (PobException ex) when (ex.Code != ErrorCodes.FormatSchema)
        {
            throw new PobException(ErrorCodes.FormatSchema, $"{_path}.{name}: {ex.Message}", ex);
        }
    }

    public PobException Fail(string name, string problem) =>
        new(ErrorCodes.FormatSchema, name.Length == 0 ? $"{_path} {problem}." : $"{_path}.{name} {problem}.");

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z")]
    private static partial Regex IdShape();

    [GeneratedRegex(@"\A[A-Z]{3}\z")]
    private static partial Regex CurrencyShape();

    [GeneratedRegex(@"\A(0|[1-9][0-9]*)\z")]
    private static partial Regex IntegerShape();

    [GeneratedRegex(@"\A[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\z")]
    private static partial Regex JwsShape();
}
