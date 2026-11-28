using System.Globalization;
using System.Text;

namespace Pob.Core.Json;

/// <summary>
/// Serializes IEEE 754 doubles the way ECMAScript <c>Number.prototype.toString</c> does,
/// as RFC 8785 section 3.2.2.3 requires.
/// </summary>
public static class EcmaNumber
{
    /// <summary>Formats a finite double. NaN and infinities are rejected.</summary>
    public static string Format(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new PobException(ErrorCodes.FormatJson, "NaN and Infinity are not valid JSON numbers.");
        }
        if (value == 0)
        {
            return "0";
        }
        if (value < 0)
        {
            return "-" + Format(-value);
        }

        // .NET Core 3.0 and later produce the shortest round-trip digits for "R".
        var (digits, n) = Decompose(value.ToString("R", CultureInfo.InvariantCulture));
        var k = digits.Length;
        var sb = new StringBuilder(32);

        if (k <= n && n <= 21)
        {
            sb.Append(digits).Append('0', n - k);
        }
        else if (0 < n && n <= 21)
        {
            sb.Append(digits, 0, n).Append('.').Append(digits, n, k - n);
        }
        else if (-6 < n && n <= 0)
        {
            sb.Append("0.").Append('0', -n).Append(digits);
        }
        else
        {
            var e = n - 1;
            sb.Append(digits[0]);
            if (k > 1)
            {
                sb.Append('.').Append(digits, 1, k - 1);
            }
            sb.Append('e').Append(e >= 0 ? '+' : '-').Append(Math.Abs(e).ToString(CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>
    /// Splits a .NET round-trip string into significant digits <c>s</c> (no leading or trailing zeros)
    /// and the decimal exponent <c>n</c> such that the value is <c>0.s x 10^n</c>.
    /// </summary>
    private static (string Digits, int N) Decompose(string text)
    {
        var exponent = 0;
        var ePos = text.IndexOfAny(['E', 'e']);
        var mantissa = text;
        if (ePos >= 0)
        {
            exponent = int.Parse(text.AsSpan(ePos + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            mantissa = text[..ePos];
        }
        var dot = mantissa.IndexOf('.', StringComparison.Ordinal);
        var intPart = dot >= 0 ? mantissa[..dot] : mantissa;
        var fracPart = dot >= 0 ? mantissa[(dot + 1)..] : string.Empty;
        var all = intPart + fracPart;
        var n = intPart.Length + exponent;

        var lead = 0;
        while (lead < all.Length - 1 && all[lead] == '0')
        {
            lead++;
        }
        all = all[lead..];
        n -= lead;
        return (all.TrimEnd('0'), n);
    }
}
