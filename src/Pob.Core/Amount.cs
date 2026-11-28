using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Pob.Core;

/// <summary>
/// A non-negative amount in minor units, in the range 0 to 2^62 - 1 (spec section 3, "Amounts").
/// </summary>
/// <remarks>
/// Arithmetic never wraps: any result outside the range throws <see cref="PobException"/> with
/// <see cref="ErrorCodes.AmountOverflow"/>.
/// </remarks>
public readonly record struct Amount : IComparable<Amount>
{
    private const ulong Max = (1UL << 62) - 1;

    /// <summary>Creates an amount, rejecting values above 2^62 - 1.</summary>
    public Amount(ulong value)
    {
        if (value > Max)
        {
            throw new PobException(ErrorCodes.AmountOverflow, "Amount exceeds 2^62 - 1.");
        }
        Value = value;
    }

    /// <summary>The amount in minor units.</summary>
    public ulong Value { get; }

    /// <summary>Zero.</summary>
    public static Amount Zero => default;

    /// <summary>The largest allowed amount, 2^62 - 1.</summary>
    public static Amount MaxValue => new(Max);

    /// <summary>Parses a canonical decimal string: digits only, no sign, no leading zeros except "0".</summary>
    public static Amount Parse(string text)
    {
        if (!TryParse(text, out var amount))
        {
            throw new PobException(ErrorCodes.FormatAmount, "Amount must be a decimal string with no sign, no leading zeros and no decimal point, at most 2^62 - 1.");
        }
        return amount;
    }

    /// <summary>Tries to parse a canonical decimal string.</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out Amount amount)
    {
        amount = default;
        if (string.IsNullOrEmpty(text) || text.Length > 19 || (text.Length > 1 && text[0] == '0'))
        {
            return false;
        }
        ulong value = 0;
        foreach (var c in text)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
            value = (value * 10) + (ulong)(c - '0');
        }
        if (value > Max)
        {
            return false;
        }
        amount = new Amount(value);
        return true;
    }

    /// <summary>Adds two amounts without wrapping.</summary>
    public static bool TryAdd(Amount a, Amount b, out Amount sum)
    {
        var total = a.Value + b.Value;
        if (total > Max)
        {
            sum = default;
            return false;
        }
        sum = new Amount(total);
        return true;
    }

    /// <summary>Adds two amounts; throws on overflow.</summary>
    public static Amount operator +(Amount a, Amount b)
    {
        return TryAdd(a, b, out var sum)
            ? sum
            : throw new PobException(ErrorCodes.AmountOverflow, "Amount addition exceeds 2^62 - 1.");
    }

    /// <summary>Subtracts two amounts; throws if the result would be negative.</summary>
    public static Amount operator -(Amount a, Amount b)
    {
        return a.Value >= b.Value
            ? new Amount(a.Value - b.Value)
            : throw new PobException(ErrorCodes.AmountOverflow, "Amount subtraction is below zero.");
    }

    /// <summary>Adds two amounts; throws on overflow.</summary>
    public static Amount Add(Amount left, Amount right) => left + right;

    /// <summary>Subtracts two amounts; throws if the result would be negative.</summary>
    public static Amount Subtract(Amount left, Amount right) => left - right;

    /// <summary>Compares two amounts.</summary>
    public static bool operator <(Amount left, Amount right) => left.Value < right.Value;

    /// <summary>Compares two amounts.</summary>
    public static bool operator >(Amount left, Amount right) => left.Value > right.Value;

    /// <summary>Compares two amounts.</summary>
    public static bool operator <=(Amount left, Amount right) => left.Value <= right.Value;

    /// <summary>Compares two amounts.</summary>
    public static bool operator >=(Amount left, Amount right) => left.Value >= right.Value;

    /// <inheritdoc />
    public int CompareTo(Amount other) => Value.CompareTo(other.Value);

    /// <summary>Writes the amount as 8-byte unsigned big-endian (<c>u64be</c>).</summary>
    public void WriteBigEndian(Span<byte> destination) => BinaryPrimitives.WriteUInt64BigEndian(destination, Value);

    /// <summary>Returns the amount as 8-byte unsigned big-endian (<c>u64be</c>).</summary>
    public byte[] ToBigEndian()
    {
        var bytes = new byte[8];
        WriteBigEndian(bytes);
        return bytes;
    }

    /// <summary>The canonical decimal string.</summary>
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}
