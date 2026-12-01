/** The PoB formats a verifier reads. Members are read in the same order as in the .NET library. */
import { type Bytes, fromHex, PobError, tryHex } from "./core.ts";
import { canonicalBytes, type Json, type JsonInput, type Plain } from "./json.ts";
import { maxTreeSize, ObjectReader } from "./reader.ts";
import type { Timestamp } from "./timestamp.ts";

export const zeroHash = "0".repeat(64);

const maxFboAccounts = 100;
const maxItems = 1000;
const maxPath = Math.log2(maxTreeSize);

/** A P-256 signature over a compact digest. */
export interface CompactSignature {
  readonly digest: Bytes;
  readonly r: Bytes;
  readonly s: Bytes;
}

/** The limits a fintech commits to, in basis points. */
export interface Policy {
  readonly warnFloorBps: number;
  readonly maxReconcilingBps: number;
}

/** One disclosed difference between bank cash and customer liabilities. */
export interface ReconcilingItem {
  readonly kind: string;
  readonly direction: "adds_to_cash" | "subtracts_from_cash";
  readonly amount: bigint;
  readonly note: string;
}

export type StatementStatus = "PASS" | "WARN" | "FAIL";

/** The reconciliation section of a statement. */
export interface Reconciliation {
  readonly attestedCash: bigint;
  readonly items: readonly ReconcilingItem[];
  readonly adjustedCash: bigint;
  readonly liabilities: bigint;
  readonly receivables: bigint;
  readonly coverageBps: number;
  readonly reconcilingBps: number;
  readonly status: StatementStatus;
  readonly policy: Policy;
}

/** The public commitment to a day's balances. */
export interface TreeCommitment {
  readonly rootHash: Bytes;
  readonly rootSum: bigint;
  readonly treeSize: number;
}

/** A daily statement. */
export interface Statement {
  readonly programId: string;
  readonly fintechId: string;
  readonly fintechName: string;
  readonly asOf: Timestamp;
  readonly currency: string;
  readonly tree: TreeCommitment;
  readonly attestations: readonly string[];
  readonly reconciliation: Reconciliation;
  readonly escrow: { readonly bundleHash: string; readonly recipientKid: string };
  readonly log: { readonly seq: number; readonly prevEntryHash: string; readonly prevStatementDigest: string };
  readonly publishedAt: Timestamp;
  readonly compact: CompactSignature;
}

/** A bank attestation. */
export interface BankAttestation {
  readonly bankId: string;
  readonly bankName: string;
  readonly programId: string;
  readonly fboAccountId: string;
  readonly asOf: Timestamp;
  readonly currency: string;
  readonly ledgerBalance: bigint;
  readonly issuedAt: Timestamp;
  readonly nonce: string;
  readonly compact: CompactSignature;
}

/** A witness and its key set, still as JSON. */
export interface ProgramWitness {
  readonly witnessId: string;
  readonly jwks: Json;
}

/** The public program description. */
export interface ProgramPublic {
  readonly programId: string;
  readonly fintechId: string;
  readonly fintechName: string;
  readonly currency: string;
  readonly bankId: string;
  readonly fboAccounts: readonly string[];
  readonly witnesses: readonly ProgramWitness[];
  readonly policy: Policy;
}

/** One sibling on the way from a leaf to the root. */
export interface PathStep {
  readonly hash: Bytes;
  readonly sum: bigint;
}

/** A customer's inclusion proof. */
export interface InclusionProof {
  readonly programId: string;
  readonly asOf: Timestamp;
  readonly statementId: string;
  readonly account: Bytes;
  readonly salt: Bytes;
  readonly balance: bigint;
  readonly leafIndex: number;
  readonly path: readonly PathStep[];
}

/** A log entry. */
export interface LogEntry {
  readonly programId: string;
  readonly seq: number;
  readonly asOf: Timestamp;
  readonly statementId: string;
  readonly prevEntryHash: string;
}

/** A log checkpoint. */
export interface Checkpoint {
  readonly programId: string;
  readonly seq: number;
  readonly entryHash: string;
  readonly createdAt: Timestamp;
}

function readPolicy(r: ObjectReader): Policy {
  return { warnFloorBps: r.integer("warn_floor_bps", 0, 10000), maxReconcilingBps: r.integer("max_reconciling_bps", 0, 10000) };
}

function readItem(r: ObjectReader): ReconcilingItem {
  return {
    kind: r.oneOf("kind", "pending_ach_credit", "pending_ach_debit", "card_settlement_in_transit", "fee_income_unswept", "other"),
    direction: r.oneOf("direction", "adds_to_cash", "subtracts_from_cash"),
    amount: r.amount("amount"),
    note: r.text("note", 0, 500),
  };
}

function readReconciliation(r: ObjectReader): Reconciliation {
  return {
    attestedCash: r.amount("attested_cash"),
    items: r.objects("reconciling_items", 0, maxItems, readItem),
    adjustedCash: r.amount("adjusted_cash"),
    liabilities: r.amount("liabilities"),
    receivables: r.amount("receivables"),
    coverageBps: r.integer("coverage_bps", 0, 10000),
    reconcilingBps: r.integer("reconciling_bps"),
    status: r.oneOf("status", "PASS", "WARN", "FAIL"),
    policy: r.object("policy", readPolicy),
  };
}

function readCompact(value: Json): CompactSignature {
  if (!(value instanceof Map)) {
    throw compactError("A compact signature must be a JSON object.");
  }
  const parts = new Map<string, Bytes>();
  for (const [name, member] of value) {
    const bytes = typeof member === "string" ? tryHex(member, 32) : null;
    if (bytes === null) {
      throw compactError(`"${name}" must be 64 lowercase hex characters.`);
    }
    if (name !== "digest" && name !== "r" && name !== "s") {
      throw compactError(`Unknown member "${name}".`);
    }
    parts.set(name, bytes);
  }
  const digest = parts.get("digest");
  const r = parts.get("r");
  const s = parts.get("s");
  if (!digest || !r || !s) {
    throw compactError("A compact signature must have digest, r and s.");
  }
  return { digest, r, s };
}

function compactError(message: string): PobError {
  return new PobError("compact.format", message);
}

/** The canonical form of the reconciliation section, to compare two of them. */
export function reconciliationBytes(section: Reconciliation): Bytes {
  return canonicalBytes({
    attested_cash: String(section.attestedCash),
    reconciling_items: section.items.map((i) => ({ kind: i.kind, direction: i.direction, amount: String(i.amount), note: i.note })),
    adjusted_cash: String(section.adjustedCash),
    liabilities: String(section.liabilities),
    receivables: String(section.receivables),
    coverage_bps: section.coverageBps,
    reconciling_bps: section.reconcilingBps,
    status: section.status,
    policy: { warn_floor_bps: section.policy.warnFloorBps, max_reconciling_bps: section.policy.maxReconcilingBps },
  });
}

export function parseStatement(input: JsonInput): Statement {
  return ObjectReader.document(input, "pob.statement", (r) => {
    const statement: Statement = {
      programId: r.id("program_id"),
      fintechId: r.id("fintech_id"),
      fintechName: r.text("fintech_name", 1, 200),
      asOf: r.time("as_of"),
      currency: r.currency("currency"),
      tree: r.object("tree", (t) => ({ rootHash: t.hex("root_hash"), rootSum: t.amount("root_sum"), treeSize: t.treeSize("tree_size") })),
      attestations: r.jwsList("attestations", 1, maxFboAccounts),
      reconciliation: r.object("reconciliation", readReconciliation),
      escrow: r.object("escrow", (e) => ({ bundleHash: e.hexText("bundle_hash"), recipientKid: e.kid("recipient_kid") })),
      log: r.object("log", (l) => ({
        seq: l.integer("seq"),
        prevEntryHash: l.hexText("prev_entry_hash"),
        prevStatementDigest: l.hexText("prev_statement_digest"),
      })),
      publishedAt: r.time("published_at"),
      compact: r.wrap("compact", readCompact),
    };
    if (statement.publishedAt.unixSeconds < statement.asOf.unixSeconds) {
      throw r.fail("published_at", "must not be before as_of");
    }
    return statement;
  });
}

export function parseAttestation(input: JsonInput): BankAttestation {
  return ObjectReader.document(input, "pob.bank-attestation", (r) => {
    const attestation: BankAttestation = {
      bankId: r.id("bank_id"),
      bankName: r.text("bank_name", 1, 200),
      programId: r.id("program_id"),
      fboAccountId: r.id("fbo_account_id"),
      asOf: r.time("as_of"),
      currency: r.currency("currency"),
      ledgerBalance: r.amount("ledger_balance"),
      issuedAt: r.time("issued_at"),
      nonce: r.hexText("nonce", 8),
      compact: r.wrap("compact", readCompact),
    };
    if (attestation.issuedAt.unixSeconds < attestation.asOf.unixSeconds) {
      throw r.fail("issued_at", "must not be before as_of");
    }
    return attestation;
  });
}

export function parseProgram(input: JsonInput): ProgramPublic {
  return ObjectReader.document(input, "pob.program-public", (r) => {
    const bank = r.object("bank", (b) => ({ bankId: b.id("bank_id"), fboAccounts: b.ids("fbo_accounts", 1, maxFboAccounts) }));
    return {
      programId: r.id("program_id"),
      fintechId: r.id("fintech_id"),
      fintechName: r.text("fintech_name", 1, 200),
      currency: r.currency("currency"),
      ...bank,
      witnesses: r.unique(
        "witnesses",
        r.objects("witnesses", 0, 100, (w) => ({ witnessId: w.id("witness_id"), jwks: w.take("jwks") })),
        (w) => w.witnessId,
      ),
      policy: r.object("policy", readPolicy),
    };
  });
}

export function parseProof(input: JsonInput): InclusionProof {
  return ObjectReader.document(input, "pob.inclusion-proof", (r) => ({
    programId: r.id("program_id"),
    asOf: r.time("as_of"),
    statementId: r.hexText("statement_id"),
    account: r.hex("acct"),
    salt: r.hex("salt"),
    balance: r.amount("balance"),
    leafIndex: r.integer("leaf_index", 0, maxTreeSize - 1),
    path: r.objects("path", 0, maxPath, (s) => ({ hash: s.hex("hash"), sum: s.amount("sum") })),
  }));
}

export function parseEntry(input: JsonInput): LogEntry {
  return ObjectReader.document(input, "pob.log-entry", (r) => ({
    programId: r.id("program_id"),
    seq: r.integer("seq"),
    asOf: r.time("as_of"),
    statementId: r.hexText("statement_id"),
    prevEntryHash: r.hexText("prev_entry_hash"),
  }));
}

export function entryBytes(entry: LogEntry): Bytes {
  return canonicalBytes({
    v: "pob/0.1",
    typ: "pob.log-entry",
    program_id: entry.programId,
    seq: entry.seq,
    as_of: entry.asOf.text,
    statement_id: entry.statementId,
    prev_entry_hash: entry.prevEntryHash,
  });
}

export function parseCheckpoint(input: JsonInput): Checkpoint {
  return ObjectReader.document(input, "pob.checkpoint", (r) => ({
    programId: r.id("program_id"),
    seq: r.integer("seq"),
    entryHash: r.hexText("entry_hash"),
    createdAt: r.time("created_at"),
  }));
}

/** The payload a witness signs for a checkpoint. */
export function cosignatureBytes(checkpoint: Checkpoint, witnessId: string): Bytes {
  const payload: Plain = {
    v: "pob/0.1",
    typ: "pob.cosignature",
    program_id: checkpoint.programId,
    seq: checkpoint.seq,
    entry_hash: checkpoint.entryHash,
    created_at: checkpoint.createdAt.text,
    witness_id: witnessId,
  };
  return canonicalBytes(payload);
}

/** The previous digest of a statement as bytes. */
export function previousDigest(statement: Statement): Bytes {
  return fromHex(statement.log.prevStatementDigest);
}
