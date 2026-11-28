using Pob.Core.Compact;
using Pob.Core.Formats;
using Pob.Core.Json;

namespace Pob.Core.Reconciliation;

/// <summary>A computed reconciliation.</summary>
/// <param name="Section">The section that goes into the statement.</param>
/// <param name="CoverageBpsUncapped">Coverage before the display cap, at most 2^53 - 1.</param>
public sealed record ReconciliationResult(ReconciliationSection Section, long CoverageBpsUncapped);

/// <summary>
/// The integer reconciliation math and amount-based status rules (spec section 5).
/// </summary>
public static class Reconciler
{
    /// <summary>One hundred percent in basis points.</summary>
    public const int FullBps = 10000;

    /// <summary>Computes the reconciliation from its inputs.</summary>
    /// <exception cref="PobException">
    /// With <see cref="ErrorCodes.AmountOverflow"/> when a total is above 2^62 - 1 or adjusted cash is below zero.
    /// </exception>
    public static ReconciliationResult Compute(
        IEnumerable<Amount> attestedBalances,
        IReadOnlyList<ReconcilingItem> items,
        Amount liabilities,
        Amount receivables,
        Policy policy)
    {
        ArgumentNullException.ThrowIfNull(attestedBalances);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(policy);

        var attested = attestedBalances.Aggregate(Amount.Zero, (sum, a) => sum + a);
        var draft = new ReconciliationSection
        {
            AttestedCash = attested,
            Items = items,
            AdjustedCash = Amount.Zero,
            Liabilities = liabilities,
            Receivables = receivables,
            CoverageBps = 0,
            ReconcilingBps = 0,
            Status = StatementStatus.None,
            Policy = policy,
        };
        var adds = draft.AddsTotal;
        var subtracts = draft.SubtractsTotal;
        var adjusted = attested + adds - subtracts;
        var coverage = liabilities == Amount.Zero ? FullBps : Bps(adjusted, liabilities);
        var reconciling = liabilities == Amount.Zero ? 0 : Bps(adds + subtracts, liabilities);
        var section = draft with
        {
            AdjustedCash = adjusted,
            CoverageBps = (int)Math.Min(coverage, FullBps),
            ReconcilingBps = reconciling,
            Status = Status(coverage, reconciling, policy),
        };
        return new ReconciliationResult(section, coverage);
    }

    /// <summary>The status from amounts and policy. Time rules are applied later by verifiers.</summary>
    public static StatementStatus Status(long coverageBpsUncapped, long reconcilingBps, Policy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (coverageBpsUncapped < policy.WarnFloorBps)
        {
            return StatementStatus.Fail;
        }
        return coverageBpsUncapped < FullBps || reconcilingBps > policy.MaxReconcilingBps
            ? StatementStatus.Warn
            : StatementStatus.Pass;
    }

    /// <summary>True when a stored section equals the recomputed one in every field.</summary>
    public static bool Matches(ReconciliationSection stored, ReconciliationSection computed)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(computed);
        return CanonicalJson.Serialize(stored.ToJsonNode()).AsSpan().SequenceEqual(CanonicalJson.Serialize(computed.ToJsonNode()));
    }

    /// <summary>The missing cash, or zero when fully backed.</summary>
    public static Amount Shortfall(ReconciliationSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        return section.AdjustedCash >= section.Liabilities ? Amount.Zero : section.Liabilities - section.AdjustedCash;
    }

    private static long Bps(Amount part, Amount whole)
    {
        var bps = (UInt128)part.Value * FullBps / whole.Value;
        return bps > (UInt128)ObjectReader.MaxSafeInteger ? ObjectReader.MaxSafeInteger : (long)bps;
    }
}
