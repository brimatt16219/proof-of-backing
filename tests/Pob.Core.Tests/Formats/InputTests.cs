using System.Text;
using Pob.Core.Formats;
using Pob.Core.Tree;

namespace Pob.Core.Tests.Formats;

public class InputTests
{
    [Theory]
    [InlineData("2026-11-25T23:59:59-05:00", 1795669199UL)]
    [InlineData("2026-11-26T04:59:59Z", 1795669199UL)]
    [InlineData("1970-01-01T00:00:00Z", 0UL)]
    [InlineData("2024-02-29T00:00:00+14:00", 1709114400UL)]
    public void Timestamps_parse_and_keep_their_text(string text, ulong unix)
    {
        var value = Timestamp.Parse(text);
        value.UnixSeconds.ShouldBe(unix);
        value.ToString().ShouldBe(text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("2026-11-25")]
    [InlineData("2026-11-25T23:59:59")]
    [InlineData("2026-11-25T23:59:59.5Z")]
    [InlineData("2026-11-25 23:59:59Z")]
    [InlineData("2026-11-25t23:59:59z")]
    [InlineData("2026-11-25T23:59:60Z")]
    [InlineData("2026-11-25T24:00:00Z")]
    [InlineData("2026-02-29T00:00:00Z")]
    [InlineData("2026-11-25T23:59:59-00:00")]
    [InlineData("2026-11-25T23:59:59+15:00")]
    [InlineData("2026-11-25T23:59:59+05:60")]
    [InlineData("2026-11-25T23:59:59Z\n")]
    [InlineData("1969-12-31T23:59:59Z")]
    [InlineData("1970-01-01T00:00:00+01:00")]
    [InlineData("0001-01-01T00:00:00+14:00")]
    public void Bad_timestamps_are_rejected(string text)
    {
        Should.Throw<PobException>(() => Timestamp.Parse(text)).Code.ShouldBe(ErrorCodes.FormatTimestamp);
    }

    [Fact]
    public void Timestamp_from_an_instant_drops_the_fraction()
    {
        Timestamp.From(new DateTimeOffset(2026, 11, 25, 23, 59, 59, 999, TimeSpan.FromHours(-5))).Text.ShouldBe("2026-11-25T23:59:59-05:00");
    }

    [Fact]
    public void Ledger_parses_signed_balances_and_both_line_endings()
    {
        LedgerCsv.Parse("customer_ref,balance\ncus_1,125000\r\ncus_2,-4100\ncus_3,0"u8)
            .ShouldBe([new("cus_1", 125000), new("cus_2", -4100), new("cus_3", 0)]);
        LedgerCsv.Parse("customer_ref,balance\n"u8).ShouldBeEmpty();
    }

    [Fact]
    public void Ledger_round_trips()
    {
        LedgerEntry[] entries = [new("a b", 1), new("é", -2)];
        LedgerCsv.Parse(LedgerCsv.Format(entries)).ShouldBe(entries);
        Should.Throw<PobException>(() => LedgerCsv.Format([new("a|b", 1)])).Code.ShouldBe(ErrorCodes.LedgerFormat);
    }

    [Theory]
    [InlineData("")]
    [InlineData("customer,balance\n")]
    [InlineData("﻿customer_ref,balance\n")]
    [InlineData("customer_ref,balance\ncus_1\n")]
    [InlineData("customer_ref,balance\ncus_1,1,2\n")]
    [InlineData("customer_ref,balance\n,1\n")]
    [InlineData("customer_ref,balance\n\n")]
    [InlineData("customer_ref,balance\na|b,1\n")]
    [InlineData("customer_ref,balance\n\"a\",1\n")]
    [InlineData("customer_ref,balance\na\tb,1\n")]
    [InlineData("customer_ref,balance\ncus_1,-0\n")]
    [InlineData("customer_ref,balance\ncus_1,+1\n")]
    [InlineData("customer_ref,balance\ncus_1,01\n")]
    [InlineData("customer_ref,balance\ncus_1,1.00\n")]
    [InlineData("customer_ref,balance\ncus_1,--1\n")]
    [InlineData("customer_ref,balance\ncus_1, 1\n")]
    [InlineData("customer_ref,balance\ncus_1,\n")]
    [InlineData("customer_ref,balance\ncus_1,4611686018427387904\n")]
    public void Malformed_ledgers_are_rejected(string text)
    {
        Should.Throw<PobException>(() => LedgerCsv.Parse(Encoding.UTF8.GetBytes(text))).Code.ShouldBe(ErrorCodes.LedgerFormat);
    }

    [Fact]
    public void Invalid_utf8_and_long_refs_are_rejected()
    {
        Should.Throw<PobException>(() => LedgerCsv.Parse([0xC3, 0x28])).Code.ShouldBe(ErrorCodes.LedgerFormat);
        LedgerCsv.IsValidRef(new string('a', 128)).ShouldBeTrue();
        LedgerCsv.IsValidRef(new string('a', 129)).ShouldBeFalse();
    }

    [Fact]
    public void Duplicate_rows_fail_without_naming_the_customer()
    {
        var ex = Should.Throw<PobException>(() => LedgerCsv.Parse("customer_ref,balance\nsecret,1\nsecret,2\n"u8));
        ex.Code.ShouldBe(ErrorCodes.LedgerDuplicate);
        ex.Message.ShouldNotContain("secret");
        ex.Message.ShouldContain("3");
    }
}
