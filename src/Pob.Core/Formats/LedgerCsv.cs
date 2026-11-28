using System.Globalization;
using System.Text;
using Pob.Core.Tree;

namespace Pob.Core.Formats;

/// <summary>
/// The private ledger snapshot file (spec section 4): UTF-8, header <c>customer_ref,balance</c>, no quoting.
/// </summary>
/// <remarks>Error messages give line numbers only, never a customer or a balance.</remarks>
public static class LedgerCsv
{
    private const string Header = "customer_ref,balance";
    private const int MaxRefLength = 128;

    /// <summary>Parses a ledger file.</summary>
    /// <exception cref="PobException">With a <c>ledger</c> code for any malformed or repeated row.</exception>
    public static IReadOnlyList<LedgerEntry> Parse(ReadOnlySpan<byte> utf8)
    {
        string text;
        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(utf8);
        }
        catch (DecoderFallbackException ex)
        {
            throw new PobException(ErrorCodes.LedgerFormat, "The ledger is not valid UTF-8.", ex);
        }

        var entries = new List<LedgerEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var number = 0;
        var rest = text.AsSpan();
        while (rest.Length > 0)
        {
            var end = rest.IndexOf('\n');
            var line = end < 0 ? rest : rest[..end];
            rest = end < 0 ? [] : rest[(end + 1)..];
            if (line.EndsWith("\r"))
            {
                line = line[..^1];
            }
            number++;
            if (number == 1)
            {
                if (!line.SequenceEqual(Header))
                {
                    throw Fail(number, $"must be the header \"{Header}\"");
                }
                continue;
            }
            var comma = line.IndexOf(',');
            if (comma < 0)
            {
                throw Fail(number, "must have two columns");
            }
            var customerRef = line[..comma].ToString();
            if (!IsValidRef(customerRef))
            {
                throw Fail(number, "has an invalid customer_ref");
            }
            if (!TryParseBalance(line[(comma + 1)..], out var balance))
            {
                throw Fail(number, "has an invalid balance");
            }
            if (!seen.Add(customerRef))
            {
                throw new PobException(ErrorCodes.LedgerDuplicate, string.Create(CultureInfo.InvariantCulture, $"Ledger line {number} repeats a customer_ref."));
            }
            entries.Add(new LedgerEntry(customerRef, balance));
        }
        return number > 0 ? entries : throw Fail(1, $"must be the header \"{Header}\"");
    }

    /// <summary>
    /// True when a customer reference is 1 to 128 UTF-16 units, with no control characters and none of <c>, | "</c>.
    /// </summary>
    public static bool IsValidRef(string customerRef)
    {
        ArgumentNullException.ThrowIfNull(customerRef);
        return customerRef.Length is >= 1 and <= MaxRefLength && !customerRef.Any(c => char.IsControl(c) || c is ',' or '|' or '"');
    }

    /// <summary>Parses a signed balance: an amount with an optional minus sign. "-0" is rejected.</summary>
    public static bool TryParseBalance(ReadOnlySpan<char> text, out long balance)
    {
        balance = 0;
        var negative = text.StartsWith("-");
        if (!Amount.TryParse((negative ? text[1..] : text).ToString(), out var magnitude) || (negative && magnitude == Amount.Zero))
        {
            return false;
        }
        balance = negative ? -(long)magnitude.Value : (long)magnitude.Value;
        return true;
    }

    /// <summary>Formats entries as a ledger file.</summary>
    public static byte[] Format(IEnumerable<LedgerEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var sb = new StringBuilder(Header).Append('\n');
        foreach (var entry in entries)
        {
            if (!IsValidRef(entry.CustomerRef))
            {
                throw new PobException(ErrorCodes.LedgerFormat, "A customer_ref cannot be written to a ledger file.");
            }
            sb.Append(entry.CustomerRef).Append(',').Append(entry.Balance.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static PobException Fail(int line, string problem) =>
        new(ErrorCodes.LedgerFormat, string.Create(CultureInfo.InvariantCulture, $"Ledger line {line} {problem}."));
}
