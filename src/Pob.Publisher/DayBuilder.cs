using System.Security.Cryptography;
using Pob.Core;
using Pob.Core.Compact;
using Pob.Core.Escrow;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;
using Pob.Core.Reconciliation;
using Pob.Core.Tree;

namespace Pob.Publisher;

/// <summary>Where the log stands before a new day.</summary>
/// <param name="Seq">The next sequence number.</param>
/// <param name="PrevEntryHash">The last entry hash, or 64 zeros.</param>
/// <param name="PrevStatementDigest">The last compact statement digest, or 64 zeros.</param>
/// <param name="PrevAsOf">The last cutoff, or null.</param>
public sealed record LogPosition(long Seq, string PrevEntryHash, string PrevStatementDigest, Timestamp? PrevAsOf)
{
    /// <summary>The position before the first statement.</summary>
    public static LogPosition Start { get; } = new(0, LogEntry.NoPrevious, LogEntry.NoPrevious, null);
}

/// <summary>Everything needed to build one day. The inputs are used as given; <see cref="DayPublisher"/> checks them first.</summary>
public sealed record DayInputs
{
    /// <summary>The public program description.</summary>
    public required ProgramPublic Program { get; init; }

    /// <summary>The smallest tree size.</summary>
    public required int MinTreeSize { get; init; }

    /// <summary>The cutoff.</summary>
    public required Timestamp AsOf { get; init; }

    /// <summary>When the statement is published.</summary>
    public required Timestamp PublishedAt { get; init; }

    /// <summary>The ledger snapshot.</summary>
    public required IReadOnlyList<LedgerEntry> Ledger { get; init; }

    /// <summary>The bank attestations as JWS compact strings.</summary>
    public required IReadOnlyList<string> Attestations { get; init; }

    /// <summary>The attested balances.</summary>
    public required IReadOnlyList<Amount> AttestedBalances { get; init; }

    /// <summary>The reconciling items.</summary>
    public required IReadOnlyList<ReconcilingItem> Items { get; init; }

    /// <summary>The log position.</summary>
    public required LogPosition Position { get; init; }

    /// <summary>The daily secret, 32 bytes. The caller zeroes it.</summary>
    public required ReadOnlyMemory<byte> DailySecret { get; init; }

    /// <summary>The escrow agent's public key.</summary>
    public required Jwk EscrowRecipient { get; init; }
}

/// <summary>One built day. Holds private data.</summary>
public sealed record BuiltDay
{
    /// <summary>The statement payload.</summary>
    public required Statement Statement { get; init; }

    /// <summary>The statement id, hex.</summary>
    public required string StatementId { get; init; }

    /// <summary>The signed statement.</summary>
    public required string StatementJws { get; init; }

    /// <summary>The log entry.</summary>
    public required LogEntry Entry { get; init; }

    /// <summary>The signed checkpoint.</summary>
    public required string CheckpointJws { get; init; }

    /// <summary>The encrypted ledger.</summary>
    public required EscrowBundle Escrow { get; init; }

    /// <summary>The tree.</summary>
    public required MerkleSumTree Tree { get; init; }

    /// <summary>Creates one customer's inclusion proof.</summary>
    public InclusionProof Prove(string customerRef) => new(Statement.ProgramId, Statement.AsOf, StatementId, Tree.Prove(customerRef));
}

/// <summary>
/// Builds a day's artifacts in dependency order: tree, reconciliation, compact signature, escrow, statement, log entry and checkpoint.
/// </summary>
public static class DayBuilder
{
    /// <summary>Builds one day.</summary>
    public static BuiltDay Build(DayInputs inputs, ISigner signer, IEscrowFormat escrowFormat)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(signer);
        ArgumentNullException.ThrowIfNull(escrowFormat);

        var program = inputs.Program;
        var tree = MerkleSumTree.Build(new TreeContext(program.ProgramId, inputs.AsOf.Text), inputs.DailySecret.Span, inputs.Ledger, inputs.MinTreeSize);
        var reconciliation = Reconciler.Compute(inputs.AttestedBalances, inputs.Items, tree.Commitment.RootSum, tree.Receivables, program.Policy).Section;

        // The compact message does not cover the escrow, so it can be signed before the bundle exists (ADR 0007).
        var compact = new CompactStatement
        {
            ProgramId = program.ProgramId,
            Seq = (ulong)inputs.Position.Seq,
            AsOfUnix = inputs.AsOf.UnixSeconds,
            RootHash = tree.Commitment.RootHash,
            RootSum = tree.Commitment.RootSum,
            TreeSize = (ulong)tree.Commitment.TreeSize,
            AttestedCash = reconciliation.AttestedCash,
            AddsTotal = reconciliation.AddsTotal,
            SubtractsTotal = reconciliation.SubtractsTotal,
            Receivables = reconciliation.Receivables,
            Status = reconciliation.Status,
            PreviousDigest = Hex.Decode(inputs.Position.PrevStatementDigest, TreeHash.Size),
        };
        var signature = CompactSignature.Sign(compact.Preimage(), signer);
        var escrow = SealLedger(inputs, tree, Hex.Encode(signature.Digest.Span), escrowFormat);

        var statement = new Statement
        {
            ProgramId = program.ProgramId,
            FintechId = program.FintechId,
            FintechName = program.FintechName,
            AsOf = inputs.AsOf,
            Currency = program.Currency,
            Tree = tree.Commitment,
            Attestations = inputs.Attestations,
            Reconciliation = reconciliation,
            Escrow = new StatementEscrow(escrow.BundleHash(), escrow.Header.RecipientKid),
            Log = new StatementLog(inputs.Position.Seq, inputs.Position.PrevEntryHash, inputs.Position.PrevStatementDigest),
            PublishedAt = inputs.PublishedAt,
            Compact = signature,
        };
        var payload = statement.ToCanonicalJson();
        Statement.Parse(payload);
        var statementId = Statement.IdOf(payload);
        var entry = new LogEntry(program.ProgramId, inputs.Position.Seq, inputs.AsOf, statementId, inputs.Position.PrevEntryHash);
        var checkpoint = new Checkpoint(program.ProgramId, entry.Seq, entry.EntryHash(), inputs.PublishedAt);
        return new BuiltDay
        {
            Statement = statement,
            StatementId = statementId,
            StatementJws = PobJws.Sign(JwsTypes.Statement, payload, signer),
            Entry = entry,
            CheckpointJws = PobJws.Sign(JwsTypes.Checkpoint, checkpoint.ToCanonicalJson(), signer),
            Escrow = escrow,
            Tree = tree,
        };
    }

    private static EscrowBundle SealLedger(DayInputs inputs, MerkleSumTree tree, string statementDigest, IEscrowFormat format)
    {
        var manifest = new EscrowManifest
        {
            ProgramId = inputs.Program.ProgramId,
            AsOf = inputs.AsOf,
            StatementDigest = statementDigest,
            DailySecret = inputs.DailySecret,
            RecordCount = inputs.Ledger.Count,
            Liabilities = tree.Commitment.RootSum,
            Receivables = tree.Receivables,
        };
        var plaintext = format.Write(manifest, inputs.Ledger);
        try
        {
            return EscrowCipher.Seal(inputs.Program.ProgramId, inputs.AsOf, statementDigest, plaintext, inputs.EscrowRecipient);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }
}
