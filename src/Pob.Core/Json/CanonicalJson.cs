using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pob.Core.Json;

/// <summary>
/// JSON Canonicalization Scheme (RFC 8785). Every signed or hashed PoB object is canonicalized with this class.
/// </summary>
public static class CanonicalJson
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Parses strict JSON and returns its canonical UTF-8 bytes.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatJson"/> when the input is not strict I-JSON.</exception>
    public static byte[] Canonicalize(ReadOnlySpan<byte> utf8Json)
    {
        using var doc = StrictJson.Parse(utf8Json.ToArray());
        return Serialize(doc.RootElement);
    }

    /// <summary>Returns the canonical UTF-8 bytes of a parsed element.</summary>
    public static byte[] Serialize(JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        WriteValue(element, buffer);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Returns the canonical UTF-8 bytes of a node tree.</summary>
    public static byte[] Serialize(JsonNode? node)
    {
        var text = node is null ? "null" : node.ToJsonString();
        return Canonicalize(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>True when the bytes are strict JSON already in canonical form.</summary>
    public static bool IsCanonical(ReadOnlySpan<byte> utf8Json)
    {
        try
        {
            return Canonicalize(utf8Json).AsSpan().SequenceEqual(utf8Json);
        }
        catch (PobException ex) when (ex.Code == ErrorCodes.FormatJson)
        {
            return false;
        }
    }

    private static void WriteValue(JsonElement element, ArrayBufferWriter<byte> w)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                WriteObject(element, w);
                break;
            case JsonValueKind.Array:
                w.Write("["u8);
                var first = true;
                foreach (var item in element.EnumerateArray())
                {
                    if (!first)
                    {
                        w.Write(","u8);
                    }
                    first = false;
                    WriteValue(item, w);
                }
                w.Write("]"u8);
                break;
            case JsonValueKind.String:
                WriteString(GetString(element), w);
                break;
            case JsonValueKind.Number:
                var number = double.Parse(element.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture);
                WriteAscii(EcmaNumber.Format(number), w);
                break;
            case JsonValueKind.True:
                w.Write("true"u8);
                break;
            case JsonValueKind.False:
                w.Write("false"u8);
                break;
            case JsonValueKind.Null:
                w.Write("null"u8);
                break;
            default:
                throw new PobException(ErrorCodes.FormatJson, "Unsupported JSON value.");
        }
    }

    private static void WriteObject(JsonElement element, ArrayBufferWriter<byte> w)
    {
        var members = new List<(string Name, JsonElement Value)>();
        foreach (var property in element.EnumerateObject())
        {
            members.Add((GetName(property), property.Value));
        }
        members.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        for (var i = 1; i < members.Count; i++)
        {
            if (string.Equals(members[i - 1].Name, members[i].Name, StringComparison.Ordinal))
            {
                throw new PobException(ErrorCodes.FormatJson, "Duplicate member name.");
            }
        }

        w.Write("{"u8);
        for (var i = 0; i < members.Count; i++)
        {
            if (i > 0)
            {
                w.Write(","u8);
            }
            WriteString(members[i].Name, w);
            w.Write(":"u8);
            WriteValue(members[i].Value, w);
        }
        w.Write("}"u8);
    }

    private static string GetString(JsonElement element)
    {
        try
        {
            return element.GetString() ?? string.Empty;
        }
        catch (InvalidOperationException ex)
        {
            throw new PobException(ErrorCodes.FormatJson, "String is not valid UTF-16.", ex);
        }
    }

    private static string GetName(JsonProperty property)
    {
        try
        {
            return property.Name;
        }
        catch (InvalidOperationException ex)
        {
            throw new PobException(ErrorCodes.FormatJson, "Member name is not valid UTF-16.", ex);
        }
    }

    private static void WriteString(string value, ArrayBufferWriter<byte> w)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                {
                    throw new PobException(ErrorCodes.FormatJson, "Lone surrogate in string.");
                }
                sb.Append(c).Append(value[i + 1]);
                i++;
                continue;
            }
            if (char.IsLowSurrogate(c))
            {
                throw new PobException(ErrorCodes.FormatJson, "Lone surrogate in string.");
            }
            switch (c)
            {
                case '"':
                    sb.Append("\\\"");
                    break;
                case '\\':
                    sb.Append("\\\\");
                    break;
                case '\b':
                    sb.Append("\\b");
                    break;
                case '\t':
                    sb.Append("\\t");
                    break;
                case '\n':
                    sb.Append("\\n");
                    break;
                case '\f':
                    sb.Append("\\f");
                    break;
                case '\r':
                    sb.Append("\\r");
                    break;
                default:
                    if (c < 0x20)
                    {
                        sb.Append("\\u00").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        sb.Append('"');
        w.Write(StrictUtf8.GetBytes(sb.ToString()));
    }

    private static void WriteAscii(string text, ArrayBufferWriter<byte> w) => w.Write(Encoding.ASCII.GetBytes(text));
}
