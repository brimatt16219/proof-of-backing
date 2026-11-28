using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;

namespace Pob.Core.Tests.Primitives;

public class AmountTests
{
    [Theory]
    [InlineData("0", 0UL)]
    [InlineData("1", 1UL)]
    [InlineData("1250000", 1250000UL)]
    [InlineData("4611686018427387903", 4611686018427387903UL)]
    public void Parse_accepts_canonical_decimal_strings(string text, ulong expected)
    {
        Amount.Parse(text).Value.ShouldBe(expected);
        Amount.Parse(text).ToString().ShouldBe(text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("01")]
    [InlineData("00")]
    [InlineData("1.0")]
    [InlineData("1e3")]
    [InlineData(" 1")]
    [InlineData("1 ")]
    [InlineData("\uff11")]
    [InlineData("4611686018427387904")]
    [InlineData("18446744073709551616")]
    [InlineData("99999999999999999999")]
    public void Parse_rejects_non_canonical_or_out_of_range_strings(string text)
    {
        var ex = Should.Throw<PobException>(() => Amount.Parse(text));
        ex.Code.ShouldBe(ErrorCodes.FormatAmount);
        Amount.TryParse(text, out _).ShouldBeFalse();
    }

    [Fact]
    public void Max_value_is_two_to_the_62_minus_one()
    {
        Amount.MaxValue.Value.ShouldBe((1UL << 62) - 1);
    }

    [Fact]
    public void Constructor_rejects_values_above_the_range()
    {
        Should.Throw<PobException>(() => new Amount(1UL << 62)).Code.ShouldBe(ErrorCodes.AmountOverflow);
    }

    [Fact]
    public void Add_at_the_limit_succeeds_and_one_more_is_an_error()
    {
        var max = Amount.MaxValue;
        (new Amount(max.Value - 5) + new Amount(5)).ShouldBe(max);
        Should.Throw<PobException>(() => max + new Amount(1)).Code.ShouldBe(ErrorCodes.AmountOverflow);
        Amount.TryAdd(max, new Amount(1), out _).ShouldBeFalse();
    }

    [Fact]
    public void Subtract_below_zero_is_an_error()
    {
        (new Amount(10) - new Amount(4)).ShouldBe(new Amount(6));
        Should.Throw<PobException>(() => new Amount(1) - new Amount(2)).Code.ShouldBe(ErrorCodes.AmountOverflow);
    }

    [Fact]
    public void Big_endian_encoding_is_eight_bytes()
    {
        new Amount(0x0102030405060708).ToBigEndian().ShouldBe(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        Amount.Zero.ToBigEndian().ShouldBe(new byte[8]);
    }

    [Property]
    public bool Sums_near_the_limit_are_rejected_not_wrapped(ulong a, ulong b)
    {
        var x = new Amount(Amount.MaxValue.Value - (a % 1000));
        var y = new Amount(b % 2000);
        var fits = x.Value + y.Value <= Amount.MaxValue.Value;
        var ok = Amount.TryAdd(x, y, out var sum);
        return ok == fits && (!ok || sum.Value == x.Value + y.Value);
    }

    [Property]
    public Property Parse_and_format_round_trip()
    {
        var gen = ArbMap.Default.GeneratorFor<ulong>().Select(v => v & Amount.MaxValue.Value);
        return Prop.ForAll(gen.ToArbitrary(), v => Amount.Parse(new Amount(v).ToString()).Value == v);
    }
}
