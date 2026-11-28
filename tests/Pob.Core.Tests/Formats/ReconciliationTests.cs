using FsCheck.Xunit;
using Pob.Core.Compact;
using Pob.Core.Formats;
using Pob.Core.Reconciliation;
using Pob.Core.Reports;

namespace Pob.Core.Tests.Formats;

public class ReconciliationTests
{
    private static ReconcilingItem Add(ulong amount) => new("pending_ach_credit", true, new Amount(amount), "");

    private static ReconcilingItem Subtract(ulong amount) => new("pending_ach_debit", false, new Amount(amount), "");

    private static ReconciliationResult Run(ulong cash, ulong liabilities, params ReconcilingItem[] items) =>
        Reconciler.Compute([new Amount(cash)], items, new Amount(liabilities), Amount.Zero, Policy.Default);

    [Fact]
    public void Spec_example_adds_up()
    {
        var result = Run(2640000000, 2639870000, Subtract(95000));

        result.Section.AdjustedCash.ShouldBe(new Amount(2639905000));
        result.Section.CoverageBps.ShouldBe(10000);
        result.CoverageBpsUncapped.ShouldBe(10000);
        result.Section.ReconcilingBps.ShouldBe(0); // 95,000 of 2,639,870,000 is 0.36 basis points.
        result.Section.Status.ShouldBe(StatementStatus.Pass);
    }

    [Theory]
    [InlineData(10000, 10000, StatementStatus.Pass, 10000)]
    [InlineData(20000, 10000, StatementStatus.Pass, 20000)]
    [InlineData(9999, 10000, StatementStatus.Warn, 9999)]
    [InlineData(9990, 10000, StatementStatus.Warn, 9990)]
    [InlineData(9989, 10000, StatementStatus.Fail, 9989)]
    [InlineData(99999999, 100000000, StatementStatus.Warn, 9999)]
    [InlineData(0, 10000, StatementStatus.Fail, 0)]
    [InlineData(0, 0, StatementStatus.Pass, 10000)]
    [InlineData(5, 0, StatementStatus.Pass, 10000)]
    public void Coverage_thresholds(ulong cash, ulong liabilities, StatementStatus status, long uncapped)
    {
        var result = Run(cash, liabilities);
        result.Section.Status.ShouldBe(status);
        result.CoverageBpsUncapped.ShouldBe(uncapped);
        result.Section.CoverageBps.ShouldBe((int)Math.Min(uncapped, 10000));
    }

    [Theory]
    [InlineData(50UL, StatementStatus.Pass)]
    [InlineData(51UL, StatementStatus.Warn)]
    public void Reconciling_items_over_the_limit_warn(ulong amount, StatementStatus status)
    {
        Run(10000 - amount, 10000, Add(amount)).Section.Status.ShouldBe(status);
    }

    [Fact]
    public void Adding_and_subtracting_items_do_not_net_out_against_the_limit()
    {
        var section = Run(10000, 10000, Add(30), Subtract(30)).Section;
        section.ReconcilingBps.ShouldBe(60);
        section.Status.ShouldBe(StatementStatus.Warn);
    }

    [Fact]
    public void Receivables_never_count_as_cash()
    {
        var result = Reconciler.Compute([new Amount(9000)], [], new Amount(10000), new Amount(5000), Policy.Default);
        result.Section.Status.ShouldBe(StatementStatus.Fail);
        Reconciler.Shortfall(result.Section).ShouldBe(new Amount(1000));
        Reconciler.Shortfall(Run(10001, 10000).Section).ShouldBe(Amount.Zero);
    }

    [Fact]
    public void Several_accounts_are_added_up()
    {
        Reconciler.Compute([new Amount(1), new Amount(2)], [], new Amount(3), Amount.Zero, Policy.Default).Section.AttestedCash.ShouldBe(new Amount(3));
    }

    [Fact]
    public void Negative_cash_and_overflow_are_errors()
    {
        var max = Amount.MaxValue.Value;
        Should.Throw<PobException>(() => Run(1, 1, Subtract(2))).Code.ShouldBe(ErrorCodes.AmountOverflow);
        Should.Throw<PobException>(() => Run(max, 1, Add(1))).Code.ShouldBe(ErrorCodes.AmountOverflow);
        Should.Throw<PobException>(() => Run(max, 1, Subtract(max), Subtract(1))).Code.ShouldBe(ErrorCodes.AmountOverflow);
        Should.Throw<PobException>(() => Reconciler.Compute([Amount.MaxValue, new Amount(1)], [], Amount.Zero, Amount.Zero, Policy.Default)).Code.ShouldBe(ErrorCodes.AmountOverflow);
    }

    [Fact]
    public void Huge_ratios_stop_at_the_largest_safe_integer()
    {
        Run(Amount.MaxValue.Value, 1).CoverageBpsUncapped.ShouldBe(9007199254740991);
    }

    [Fact]
    public void Matches_detects_any_stored_difference()
    {
        var section = Run(10000, 10000, Add(10)).Section;
        Reconciler.Matches(section, Run(10000, 10000, Add(10)).Section).ShouldBeTrue();
        Reconciler.Matches(section with { AdjustedCash = new Amount(1) }, section).ShouldBeFalse();
        Reconciler.Matches(section with { CoverageBps = 9999 }, section).ShouldBeFalse();
        Reconciler.Matches(section with { ReconcilingBps = 9 }, section).ShouldBeFalse();
        Reconciler.Matches(section with { Status = StatementStatus.Warn }, section).ShouldBeFalse();
        Reconciler.Matches(section with { Items = [Add(11)] }, section).ShouldBeFalse();
        Reconciler.Matches(section with { Policy = new Policy(9000, 50) }, section).ShouldBeFalse();
    }

    [Property]
    public bool Adding_cash_never_makes_the_status_worse(uint cash, uint extra, uint liabilities, uint item) =>
        Run((ulong)cash + extra, liabilities, Add(item)).Section.Status <= Run(cash, liabilities, Add(item)).Section.Status;

    [Property]
    public bool Adding_liabilities_never_makes_the_status_better_without_items(uint cash, uint liabilities, uint extra) =>
        Run(cash, (ulong)liabilities + extra).Section.Status >= Run(cash, liabilities).Section.Status;

    [Property]
    public bool Adding_liabilities_never_raises_coverage_or_hides_a_failure(uint cash, uint liabilities, uint extra, uint item)
    {
        var before = Run(cash, (ulong)liabilities + 1, Add(item));
        var after = Run(cash, (ulong)liabilities + 1 + extra, Add(item));
        return after.CoverageBpsUncapped <= before.CoverageBpsUncapped
            && (before.Section.Status != StatementStatus.Fail || after.Section.Status == StatementStatus.Fail);
    }

    [Fact]
    public void Publishing_late_means_more_than_36_hours()
    {
        var asOf = Timestamp.Parse("2026-11-25T23:59:59-05:00");
        TimeRules.IsPublishedLate(asOf, Timestamp.Parse("2026-11-27T11:59:59-05:00")).ShouldBeFalse();
        TimeRules.IsPublishedLate(asOf, Timestamp.Parse("2026-11-27T12:00:00-05:00")).ShouldBeTrue();
    }

    [Fact]
    public void Stale_means_more_than_72_hours()
    {
        var asOf = Timestamp.Parse("2026-11-25T23:59:59-05:00");
        TimeRules.IsStale(asOf, asOf.Value.AddHours(72)).ShouldBeFalse();
        TimeRules.IsStale(asOf, asOf.Value.AddHours(72).AddTicks(1)).ShouldBeTrue();
    }

    [Theory]
    [InlineData("2026-11-25", "2026-11-25", 0)]
    [InlineData("2026-11-25", "2026-11-24", 0)]
    [InlineData("2026-11-25", "2026-11-26", 0)]
    [InlineData("2026-11-27", "2026-11-30", 0)]
    [InlineData("2026-11-27", "2026-12-01", 1)]
    [InlineData("2026-11-25", "2026-12-02", 4)]
    [InlineData("2026-11-28", "2026-12-06", 5)]
    public void Weekends_are_not_missed_days(string from, string to, int expected)
    {
        var f = DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture);
        var t = DateOnly.Parse(to, System.Globalization.CultureInfo.InvariantCulture);
        TimeRules.MissedBusinessDays(f, t).ShouldBe(expected);
    }

    [Property]
    public bool Missed_days_match_a_plain_count(ushort start, ushort length)
    {
        var from = new DateOnly(2026, 1, 1).AddDays(start % 1000);
        var to = from.AddDays(length % 200);
        var plain = Enumerable.Range(1, Math.Max(0, to.DayNumber - from.DayNumber - 1))
            .Count(i => from.AddDays(i).DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday));
        return TimeRules.MissedBusinessDays(from, to) == plain;
    }

    [Theory]
    [InlineData(0, CheckOutcome.Pass, CheckOutcome.Pass)]
    [InlineData(1, CheckOutcome.Warn, CheckOutcome.Warn)]
    [InlineData(2, CheckOutcome.Warn, CheckOutcome.Warn)]
    [InlineData(3, CheckOutcome.Warn, CheckOutcome.Fail)]
    public void Gap_outcomes(int missed, CheckOutcome log, CheckOutcome posting)
    {
        TimeRules.LogGap(missed).ShouldBe(log);
        TimeRules.PostingGap(missed).ShouldBe(posting);
    }
}
