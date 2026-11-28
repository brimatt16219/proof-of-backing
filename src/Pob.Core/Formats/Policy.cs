using System.Text.Json.Nodes;

namespace Pob.Core.Formats;

/// <summary>The limits a fintech commits to (spec section 5).</summary>
/// <param name="WarnFloorBps">Coverage below this is FAIL.</param>
/// <param name="MaxReconcilingBps">Reconciling items above this are WARN.</param>
public sealed record Policy(int WarnFloorBps, int MaxReconcilingBps)
{
    /// <summary>The default policy: 9990 and 50.</summary>
    public static Policy Default { get; } = new(9990, 50);

    internal static Policy Read(ObjectReader r) => new(
        (int)r.Integer("warn_floor_bps", 0, 10000),
        (int)r.Integer("max_reconciling_bps", 0, 10000));

    /// <summary>The JSON form.</summary>
    public JsonObject ToJsonNode() => new()
    {
        ["warn_floor_bps"] = WarnFloorBps,
        ["max_reconciling_bps"] = MaxReconcilingBps,
    };
}
