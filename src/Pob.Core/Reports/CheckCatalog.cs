namespace Pob.Core.Reports;

/// <summary>What a failed check means for the report status.</summary>
public enum CheckKind
{
    /// <summary>Cryptography or format. A failure makes the report INVALID.</summary>
    Integrity,

    /// <summary>Money or missing days. A failure makes the report FAIL, and a warning makes it WARN.</summary>
    Economic,

    /// <summary>Timing or disclosure. It only warns.</summary>
    Advisory,
}

/// <summary>One check that verifiers can report.</summary>
/// <param name="Id">The stable id.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Description">What the check tests.</param>
public sealed record CheckDefinition(string Id, CheckKind Kind, string Description);

/// <summary>The fixed list of checks in <c>pob/0.1</c>.</summary>
public static class CheckCatalog
{
    /// <summary>Every check, in report order.</summary>
    public static IReadOnlyList<CheckDefinition> All { get; } =
    [
        new("statement.format", CheckKind.Integrity, "The statement is canonical JSON that matches its schema."),
        new("statement.signature", CheckKind.Integrity, "The fintech's JWS signature verifies with a key in its JWKS."),
        new("statement.compact", CheckKind.Integrity, "The compact digest matches the statement fields and its signature verifies."),
        new("statement.program", CheckKind.Integrity, "The statement matches the public program description, including its policy."),
        new("attestation.format", CheckKind.Integrity, "Every attestation is canonical JSON that matches its schema."),
        new("attestation.signature", CheckKind.Integrity, "Every attestation JWS verifies with a key in the bank's JWKS."),
        new("attestation.compact", CheckKind.Integrity, "Every attestation's compact digest matches its fields and its signature verifies."),
        new("attestation.binding", CheckKind.Integrity, "Every attestation names the statement's program, currency and bank."),
        new("attestation.freshness", CheckKind.Integrity, "Every attestation has the statement's cutoff."),
        new("attestation.accounts", CheckKind.Integrity, "Each declared FBO account is attested exactly once, and no other."),
        new("reconcile.math", CheckKind.Integrity, "Every reconciliation number equals the recomputed one."),
        new("reconcile.coverage", CheckKind.Economic, "Adjusted cash covers liabilities."),
        new("reconcile.limit", CheckKind.Advisory, "Reconciling items are within the policy limit."),
        new("policy.local", CheckKind.Economic, "The statement meets the verifier's own stricter policy."),
        new("statement.timeliness", CheckKind.Advisory, "The statement was published within 36 hours of its cutoff."),
        new("statement.staleness", CheckKind.Advisory, "The verifier ran within 72 hours of the cutoff."),
        new("proof.format", CheckKind.Integrity, "The inclusion proof matches its schema."),
        new("proof.statement", CheckKind.Integrity, "The proof names this statement, program and cutoff."),
        new("proof.account", CheckKind.Integrity, "The proof is for this customer."),
        new("proof.path_length", CheckKind.Integrity, "The path length matches the tree size."),
        new("proof.leaf_index", CheckKind.Integrity, "The leaf index is inside the tree."),
        new("proof.overflow", CheckKind.Integrity, "No sum along the path exceeds 2^62 - 1."),
        new("proof.root_match", CheckKind.Integrity, "The path leads to the statement's root hash and sum."),
        new("log.format", CheckKind.Integrity, "Every log entry matches its schema and is stored at its own sequence number."),
        new("log.chain", CheckKind.Integrity, "Entries link, sequence numbers rise by one and cutoffs increase."),
        new("log.statement", CheckKind.Integrity, "Each log entry names the statement at that sequence number."),
        new("log.checkpoint", CheckKind.Integrity, "The checkpoint is signed by the fintech and matches the log."),
        new("log.witness_quorum", CheckKind.Integrity, "Enough known witnesses signed the checkpoint."),
        new("log.business_days", CheckKind.Advisory, "The log did not skip a business day."),
        new("log.posting_gap", CheckKind.Economic, "The program has not stopped posting."),
        new("escrow.bundle_hash", CheckKind.Integrity, "The escrow bundle hash is the one in the statement."),
        new("escrow.decrypt", CheckKind.Integrity, "The escrow bundle decrypts and its contents are well formed."),
        new("escrow.accounts_unique", CheckKind.Integrity, "Every customer appears exactly once with the right account commitment."),
        new("escrow.totals", CheckKind.Integrity, "The escrowed totals equal the statement's totals."),
        new("escrow.root_match", CheckKind.Integrity, "The tree rebuilt from escrow has the statement's root."),
        new("chain.program", CheckKind.Integrity, "The registered program matches the published keys, policy and FBO accounts."),
        new("chain.statement_match", CheckKind.Integrity, "The onchain statement equals the published one."),
        new("chain.sequence", CheckKind.Integrity, "Onchain sequence numbers have no gap and match the file log."),
        new("chain.finality", CheckKind.Advisory, "The onchain statement is final."),
    ];

    private static readonly Dictionary<string, CheckDefinition> ById = All.ToDictionary(c => c.Id, StringComparer.Ordinal);

    /// <summary>Finds a check by id.</summary>
    public static CheckDefinition? Find(string id) => ById.GetValueOrDefault(id);
}
