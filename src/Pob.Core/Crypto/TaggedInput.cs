using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Pob.Core.Crypto;

/// <summary>
/// Builds a domain-separated hash input: <c>tag || 0x00 || parts...</c> (spec section 3).
/// </summary>
public sealed class TaggedInput
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly ArrayBufferWriter<byte> _buffer = new(128);

    /// <summary>Starts an input with the given ASCII tag followed by a zero byte.</summary>
    public TaggedInput(string tag)
    {
        _buffer.Write(Encoding.ASCII.GetBytes(tag));
        _buffer.Write((ReadOnlySpan<byte>)[0]);
    }

    /// <summary>Appends raw bytes.</summary>
    public TaggedInput Append(ReadOnlySpan<byte> bytes)
    {
        _buffer.Write(bytes);
        return this;
    }

    /// <summary>Appends <c>lp(x)</c>: a 4-byte big-endian length followed by the bytes.</summary>
    public TaggedInput AppendLp(ReadOnlySpan<byte> bytes)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)bytes.Length);
        _buffer.Write(len);
        _buffer.Write(bytes);
        return this;
    }

    /// <summary>Appends <c>lp(utf8(x))</c>. Strings with lone surrogates are rejected.</summary>
    public TaggedInput AppendLp(string text) => AppendLp(EncodeUtf8(text));

    /// <summary>Appends an amount as <c>u64be</c>.</summary>
    public TaggedInput AppendU64(Amount amount) => AppendU64(amount.Value);

    /// <summary>Appends an unsigned integer as <c>u64be</c>.</summary>
    public TaggedInput AppendU64(ulong value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        _buffer.Write(bytes);
        return this;
    }

    /// <summary>The bytes built so far.</summary>
    public byte[] ToArray() => _buffer.WrittenSpan.ToArray();

    /// <summary>SHA-256 of the built bytes.</summary>
    public byte[] Sha256() => SHA256.HashData(_buffer.WrittenSpan);

    /// <summary>HMAC-SHA-256 of the built bytes under <paramref name="key"/>.</summary>
    public byte[] HmacSha256(ReadOnlySpan<byte> key) => HMACSHA256.HashData(key, _buffer.WrittenSpan);

    /// <summary>Returns <c>lp(utf8(x))</c> on its own, without a tag (spec section 6, program and FBO keys).</summary>
    internal static byte[] LengthPrefixed(string text)
    {
        var bytes = EncodeUtf8(text);
        var output = new byte[4 + bytes.Length];
        BinaryPrimitives.WriteUInt32BigEndian(output, (uint)bytes.Length);
        bytes.CopyTo(output, 4);
        return output;
    }

    /// <summary>Encodes text as UTF-8, rejecting lone surrogates.</summary>
    internal static byte[] EncodeUtf8(string text)
    {
        try
        {
            return StrictUtf8.GetBytes(text);
        }
        catch (EncoderFallbackException ex)
        {
            throw new PobException(ErrorCodes.FormatJson, "Text is not valid UTF-16.", ex);
        }
    }
}
