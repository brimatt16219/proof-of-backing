using System.Text.Json.Nodes;
using Pob.Core.Json;

namespace Pob.Core.Formats;

/// <summary>One disclosed difference between bank cash and customer liabilities (spec section 4).</summary>
/// <param name="Kind">The category.</param>
/// <param name="AddsToCash">True for <c>adds_to_cash</c>, false for <c>subtracts_from_cash</c>.</param>
/// <param name="Amount">The amount.</param>
/// <param name="Note">A short public explanation.</param>
public sealed record ReconcilingItem(string Kind, bool AddsToCash, Amount Amount, string Note)
{
    private const string Adds = "adds_to_cash";
    private const string Subtracts = "subtracts_from_cash";

    internal static ReconcilingItem Read(ObjectReader r) => new(
        r.OneOf("kind", "pending_ach_credit", "pending_ach_debit", "card_settlement_in_transit", "fee_income_unswept", "other"),
        r.OneOf("direction", Adds, Subtracts) == Adds,
        r.Amount("amount"),
        r.Text("note", 0, 500));

    /// <summary>The JSON form.</summary>
    public JsonObject ToJsonNode() => new()
    {
        ["kind"] = Kind,
        ["direction"] = AddsToCash ? Adds : Subtracts,
        ["amount"] = Amount.ToString(),
        ["note"] = Note,
    };
}

/// <summary>The private reconciling items input for one program and day.</summary>
/// <param name="ProgramId">The program id.</param>
/// <param name="AsOf">The cutoff the items belong to.</param>
/// <param name="Items">The items, possibly empty.</param>
public sealed record ReconcilingItemsFile(string ProgramId, Timestamp AsOf, IReadOnlyList<ReconcilingItem> Items)
{
    /// <summary>The most items allowed in one day.</summary>
    public const int MaxItems = 1000;

    /// <summary>Parses the file strictly.</summary>
    public static ReconcilingItemsFile Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.ReconcilingItems, r =>
        new ReconcilingItemsFile(r.Id("program_id"), r.Time("as_of"), r.Objects("items", 0, MaxItems, ReconcilingItem.Read)));

    /// <summary>The canonical JSON form.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = JsonBuild.Document(FormatTypes.ReconcilingItems);
        json["program_id"] = ProgramId;
        json["as_of"] = AsOf.Text;
        json["items"] = JsonBuild.Objects(Items.Select(i => i.ToJsonNode()));
        return CanonicalJson.Serialize(json);
    }
}
