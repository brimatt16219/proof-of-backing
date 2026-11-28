using Pob.Core.Formats;
using Pob.Core.Reports;

namespace Pob.Core.Reconciliation;

/// <summary>
/// The time-based status rules (spec sections 5 and 8). Business days are Monday to Friday; holidays are not known.
/// </summary>
public static class TimeRules
{
    private const int FailAfterMissedDays = 3;

    private static readonly TimeSpan PublishLimit = TimeSpan.FromHours(36);
    private static readonly TimeSpan StaleLimit = TimeSpan.FromHours(72);

    /// <summary>True when a statement was published more than 36 hours after its cutoff.</summary>
    public static bool IsPublishedLate(Timestamp asOf, Timestamp publishedAt)
    {
        ArgumentNullException.ThrowIfNull(asOf);
        ArgumentNullException.ThrowIfNull(publishedAt);
        return publishedAt.Value - asOf.Value > PublishLimit;
    }

    /// <summary>True when a verifier runs more than 72 hours after the cutoff.</summary>
    public static bool IsStale(Timestamp asOf, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(asOf);
        return now - asOf.Value > StaleLimit;
    }

    /// <summary>Counts Mondays to Fridays strictly between two dates. Zero when <paramref name="to"/> is not after <paramref name="from"/>.</summary>
    public static int MissedBusinessDays(DateOnly from, DateOnly to)
    {
        var days = to.DayNumber - from.DayNumber - 1;
        if (days <= 0)
        {
            return 0;
        }
        var count = days / 7 * 5;
        for (var i = 1; i <= days % 7; i++)
        {
            if (from.AddDays(i).DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>The result for a gap between two log entries: any missed business day is a warning.</summary>
    public static CheckOutcome LogGap(int missedBusinessDays) => missedBusinessDays > 0 ? CheckOutcome.Warn : CheckOutcome.Pass;

    /// <summary>The result for a program that has stopped posting: a warning after one missed business day, a failure after three.</summary>
    public static CheckOutcome PostingGap(int missedBusinessDays) => missedBusinessDays switch
    {
        >= FailAfterMissedDays => CheckOutcome.Fail,
        > 0 => CheckOutcome.Warn,
        _ => CheckOutcome.Pass,
    };
}
