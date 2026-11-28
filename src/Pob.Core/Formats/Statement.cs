using System.Text.Json.Nodes;
using Pob.Core.Compact;
using Pob.Core.Crypto;
using Pob.Core.Json;
using Pob.Core.Tree;

namespace Pob.Core.Formats;

/// <summary>The reconciliation section of a statement (spec sections 4 and 5).</summary>
public sealed record ReconciliationSection
{
    /// <summary>The sum of attested balances.</summary>
    public required Amount AttestedCash { get; init; }

    /// <summary>The disclosed items.</summary>
    public required IReadOnlyList<ReconcilingItem> Items { get; init; }

    /// <summary>Cash after the items.</summary>
    public required Amount AdjustedCash { get; init; }

    /// <summary>Total customer liabilities.</summary>
    public required Amount Liabilities { get; init; }

    /// <summary>The sum of overdrawn balances.</summary>
    public required Amount Receivables { get; init; }

    /// <summary>Coverage in basis points, capped at 10000.</summary>
    public required int CoverageBps { get; init; }

    /// <summary>The size of the items against liabilities, in basis points.</summary>
    public required long ReconcilingBps { get; init; }

    /// <summary>The status from the amounts and the policy only.</summary>
    public required StatementStatus Status { get; init; }

    /// <summary>The policy.</summary>
    public required Policy Policy { get; init; }

    /// <summary>The sum of items that add to cash.</summary>
    public Amount AddsTotal => Total(addsToCash: true);

    /// <summary>The sum of items that subtract from cash.</summary>
    public Amount SubtractsTotal => Total(addsToCash: false);

    internal static ReconciliationSection Read(ObjectReader r) => new()
    {
        AttestedCash = r.Amount("attested_cash"),
        Items = r.Objects("reconciling_items", 0, ReconcilingItemsFile.MaxItems, ReconcilingItem.Read),
        AdjustedCash = r.Amount("adjusted_cash"),
        Liabilities = r.Amount("liabilities"),
        Receivables = r.Amount("receivables"),
        CoverageBps = (int)r.Integer("coverage_bps", 0, 10000),
        ReconcilingBps = r.Integer("reconciling_bps"),
        Status = r.OneOf("status", "PASS", "WARN", "FAIL") switch
        {
            "PASS" => StatementStatus.Pass,
            "WARN" => StatementStatus.Warn,
            _ => StatementStatus.Fail,
        },
        Policy = r.Object("policy", Policy.Read),
    };

    /// <summary>The JSON form.</summary>
    public JsonObject ToJsonNode() => new()
    {
        ["attested_cash"] = AttestedCash.ToString(),
        ["reconciling_items"] = JsonBuild.Objects(Items.Select(i => i.ToJsonNode())),
        ["adjusted_cash"] = AdjustedCash.ToString(),
        ["liabilities"] = Liabilities.ToString(),
        ["receivables"] = Receivables.ToString(),
        ["coverage_bps"] = CoverageBps,
        ["reconciling_bps"] = ReconcilingBps,
        ["status"] = Status switch
        {
            StatementStatus.Pass => "PASS",
            StatementStatus.Warn => "WARN",
            StatementStatus.Fail => "FAIL",
            _ => throw new PobException(ErrorCodes.FormatSchema, "A statement status must be PASS, WARN or FAIL."),
        },
        ["policy"] = Policy.ToJsonNode(),
    };

    private Amount Total(bool addsToCash) =>
        Items.Where(i => i.AddsToCash == addsToCash).Aggregate(Amount.Zero, (sum, i) => sum + i.Amount);
}

/// <summary>The escrow reference in a statement.</summary>
/// <param name="BundleHash">SHA-256 of the canonical escrow bundle, hex.</param>
/// <param name="RecipientKid">The escrow agent's key thumbprint.</param>
public sealed record StatementEscrow(string BundleHash, string RecipientKid);

/// <summary>The log position of a statement.</summary>
/// <param name="Seq">The sequence number, from 0.</param>
/// <param name="PrevEntryHash">The previous log entry hash, hex, or 64 zeros.</param>
/// <param name="PrevStatementDigest">The previous compact statement digest, hex, or 64 zeros.</param>
public sealed record StatementLog(long Seq, string PrevEntryHash, string PrevStatementDigest);

/// <summary>The payload of a daily statement (spec section 4).</summary>
public sealed record Statement
{
    /// <summary>The program id.</summary>
    public required string ProgramId { get; init; }

    /// <summary>The fintech id.</summary>
    public required string FintechId { get; init; }

    /// <summary>The fintech name.</summary>
    public required string FintechName { get; init; }

    /// <summary>The cutoff.</summary>
    public required Timestamp AsOf { get; init; }

    /// <summary>The currency code.</summary>
    public required string Currency { get; init; }

    /// <summary>The tree commitment.</summary>
    public required TreeCommitment Tree { get; init; }

    /// <summary>The bank attestations as JWS compact strings.</summary>
    public required IReadOnlyList<string> Attestations { get; init; }

    /// <summary>The reconciliation.</summary>
    public required ReconciliationSection Reconciliation { get; init; }

    /// <summary>The escrow reference.</summary>
    public required StatementEscrow Escrow { get; init; }

    /// <summary>The log position.</summary>
    public required StatementLog Log { get; init; }

    /// <summary>When the fintech published. Not before the cutoff.</summary>
    public required Timestamp PublishedAt { get; init; }

    /// <summary>The fintech's compact signature.</summary>
    public required CompactSignature Compact { get; init; }

    /// <summary>Parses the payload strictly.</summary>
    public static Statement Parse(ReadOnlyMemory<byte> utf8) => ObjectReader.ParseDocument(utf8, FormatTypes.Statement, r =>
    {
        var value = new Statement
        {
            ProgramId = r.Id("program_id"),
            FintechId = r.Id("fintech_id"),
            FintechName = r.Text("fintech_name", 1, 200),
            AsOf = r.Time("as_of"),
            Currency = r.Currency("currency"),
            Tree = r.Object("tree", t => new TreeCommitment(Hex.Decode(t.HexText("root_hash"), 32), t.Amount("root_sum"), t.TreeSize("tree_size"))),
            Attestations = r.Strings("attestations", 1, ProgramFields.MaxFboAccounts, r.AsJws),
            Reconciliation = r.Object("reconciliation", ReconciliationSection.Read),
            Escrow = r.Object("escrow", e => new StatementEscrow(e.HexText("bundle_hash"), e.Kid("recipient_kid"))),
            Log = r.Object("log", l => new StatementLog(l.Integer("seq"), l.HexText("prev_entry_hash"), l.HexText("prev_statement_digest"))),
            PublishedAt = r.Time("published_at"),
            Compact = r.Compact("compact"),
        };
        return value.PublishedAt.Value >= value.AsOf.Value ? value : throw r.Fail("published_at", "must not be before as_of");
    });

    /// <summary>The fields the compact signature covers.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.AmountOverflow"/> when the item totals are out of range.</exception>
    public CompactStatement ToCompact() => new()
    {
        ProgramId = ProgramId,
        Seq = (ulong)Log.Seq,
        AsOfUnix = AsOf.UnixSeconds,
        RootHash = Tree.RootHash,
        RootSum = Tree.RootSum,
        TreeSize = (ulong)Tree.TreeSize,
        AttestedCash = Reconciliation.AttestedCash,
        AddsTotal = Reconciliation.AddsTotal,
        SubtractsTotal = Reconciliation.SubtractsTotal,
        Receivables = Reconciliation.Receivables,
        Status = Reconciliation.Status,
        PreviousDigest = Hex.Decode(Log.PrevStatementDigest, 32),
    };

    /// <summary>The statement id: SHA-256 of the canonical payload, hex.</summary>
    public string StatementId() => IdOf(ToCanonicalJson());

    /// <summary>The statement id of canonical payload bytes.</summary>
    public static string IdOf(ReadOnlySpan<byte> canonicalPayload) => Hex.Encode(CryptoPrimitives.Sha256(canonicalPayload));

    /// <summary>The canonical JSON payload.</summary>
    public byte[] ToCanonicalJson()
    {
        var json = JsonBuild.Document(FormatTypes.Statement);
        json["program_id"] = ProgramId;
        json["fintech_id"] = FintechId;
        json["fintech_name"] = FintechName;
        json["as_of"] = AsOf.Text;
        json["currency"] = Currency;
        json["tree"] = new JsonObject
        {
            ["root_hash"] = Hex.Encode(Tree.RootHash.Span),
            ["root_sum"] = Tree.RootSum.ToString(),
            ["tree_size"] = Tree.TreeSize,
        };
        json["attestations"] = JsonBuild.Strings(Attestations);
        json["reconciliation"] = Reconciliation.ToJsonNode();
        json["escrow"] = new JsonObject { ["bundle_hash"] = Escrow.BundleHash, ["recipient_kid"] = Escrow.RecipientKid };
        json["log"] = new JsonObject
        {
            ["seq"] = Log.Seq,
            ["prev_entry_hash"] = Log.PrevEntryHash,
            ["prev_statement_digest"] = Log.PrevStatementDigest,
        };
        json["published_at"] = PublishedAt.Text;
        json["compact"] = Compact.ToJsonNode();
        return CanonicalJson.Serialize(json);
    }
}
