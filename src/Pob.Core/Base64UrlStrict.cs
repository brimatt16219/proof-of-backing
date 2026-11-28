using System.Buffers;
using System.Buffers.Text;

namespace Pob.Core;

/// <summary>
/// Base64url without padding (RFC 7515 section 2), with strict decoding that accepts only the canonical encoding.
/// </summary>
public static class Base64UrlStrict
{
    /// <summary>Encodes bytes as unpadded base64url.</summary>
    public static string Encode(ReadOnlySpan<byte> bytes) => Base64Url.EncodeToString(bytes);

    /// <summary>
    /// Decodes unpadded base64url. Rejects padding, whitespace, characters outside the URL-safe alphabet
    /// and encodings with non-zero trailing bits, so every byte string has exactly one accepted text form.
    /// </summary>
    public static byte[] Decode(string text)
    {
        if (!TryDecode(text, out var bytes))
        {
            throw new PobException(ErrorCodes.FormatBase64Url, "Expected canonical unpadded base64url.");
        }
        return bytes;
    }

    /// <summary>Tries to decode canonical unpadded base64url.</summary>
    public static bool TryDecode(string? text, out byte[] bytes)
    {
        bytes = [];
        if (text is null || text.Length % 4 == 1)
        {
            return false;
        }
        foreach (var c in text)
        {
            if (c is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_'))
            {
                return false;
            }
        }
        var decoded = new byte[Base64Url.GetMaxDecodedLength(text.Length)];
        var status = Base64Url.DecodeFromChars(text, decoded, out var consumed, out var written);
        if (status != OperationStatus.Done || consumed != text.Length)
        {
            return false;
        }
        var result = decoded.AsSpan(0, written).ToArray();
        if (!string.Equals(Base64Url.EncodeToString(result), text, StringComparison.Ordinal))
        {
            return false;
        }
        bytes = result;
        return true;
    }
}
