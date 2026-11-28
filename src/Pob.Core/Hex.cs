namespace Pob.Core;

/// <summary>
/// Lowercase hex encoding with strict decoding (spec section 4: hashes and salts are lowercase hex).
/// </summary>
public static class Hex
{
    /// <summary>Encodes bytes as lowercase hex.</summary>
    public static string Encode(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(bytes);

    /// <summary>Decodes lowercase hex of exactly <paramref name="byteLength"/> bytes.</summary>
    public static byte[] Decode(string text, int byteLength)
    {
        if (!TryDecode(text, byteLength, out var bytes))
        {
            throw new PobException(ErrorCodes.FormatHex, $"Expected {byteLength * 2} lowercase hex characters.");
        }
        return bytes;
    }

    /// <summary>Tries to decode lowercase hex of exactly <paramref name="byteLength"/> bytes.</summary>
    public static bool TryDecode(string? text, int byteLength, out byte[] bytes)
    {
        bytes = [];
        if (text is null || text.Length != byteLength * 2)
        {
            return false;
        }
        foreach (var c in text)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }
        bytes = Convert.FromHexString(text);
        return true;
    }
}
