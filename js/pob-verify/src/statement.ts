/** Verification of one statement: signatures, program, attestations, math, status and time rules (spec sections 4 and 5). */
import { addAmounts, PobError, subtractAmounts, toHex, equalBytes } from "./core.ts";
import {
  type BankAttestation, parseAttestation, parseProgram, parseStatement, type Policy, type ProgramPublic, type Reconciliation,
  reconciliationBytes, type Statement, type StatementStatus,
} from "./formats.ts";
import { attestationPreimage, checkCompact, itemTotal, statementPreimage } from "./hashing.ts";
import type { JsonInput } from "./json.ts";
import { KeySet, sha256, verifyJws, type VerifyKey } from "./keys.ts";
import { ReportBuilder, type VerificationReport } from "./report.ts";
import { Timestamp } from "./timestamp.ts";

const fullBps = 10000;
const publishLimitSeconds = 36 * 3600;
const staleLimitSeconds = 72 * 3600;

/** A statement and what to check it against. */
export interface StatementInput {
  /** The signed statement. */
  readonly statementJws: string;

  /** The public program description. */
  readonly program: JsonInput;

  /** The fintech's keys. */
  readonly fintechJwks: JsonInput;

  /** The bank's keys. The bank's own address is authoritative. */
  readonly bankJwks: JsonInput;

  /** The time of the check. A string keeps its written offset. */
  readonly now: Date | string;

  /** The verifier's own policy. The stricter value of each rule applies. */
  readonly localPolicy?: Policy;
}

/** The parsed program description and keys. */
export interface ProgramFiles {
  readonly program: ProgramPublic;
  readonly fintechKeys: KeySet;
  readonly bankKeys: KeySet;
}

/** Parses the program description and keys. */
export async function parseFiles(input: Pick<StatementInput, "program" | "fintechJwks" | "bankJwks">): Promise<ProgramFiles> {
  return {
    program: parseProgram(input.program),
    fintechKeys: await KeySet.parse(input.fintechJwks),
    bankKeys: await KeySet.parse(input.bankJwks),
  };
}

/**
 * Verifies a statement from files alone.
 * @throws PobError when the program description or a key set is malformed.
 */
export async function verifyStatement(input: StatementInput): Promise<VerificationReport> {
  const report = new ReportBuilder();
  const now = Timestamp.fromNow(input.now);
  await checkStatement(report, input.statementJws, await parseFiles(input), now, input.localPolicy);
  return report.build(now);
}

/** Runs every check of a statement. Returns null when it cannot be opened. */
export async function checkStatement(
  report: ReportBuilder, statementJws: string, files: ProgramFiles, now: Timestamp, localPolicy?: Policy,
): Promise<Statement | null> {
  const jws = await verifyJws(statementJws, "pob-statement+jws", files.fintechKeys);
  if (!jws.valid) {
    report.add(jws.code === "format.canonical" ? "statement.format" : "statement.signature", "fail", jws.detail);
    return null;
  }
  report.pass("statement.signature");
  let statement: Statement;
  try {
    statement = parseStatement(jws.payload);
    await statementPreimage(statement);
  } catch (error) {
    if (!(error instanceof PobError)) {
      throw error;
    }
    report.add("statement.format", "fail", error.message);
    return null;
  }
  report.pass("statement.format");
  report.programId = statement.programId;
  report.asOf = statement.asOf;
  report.statementId = toHex(await sha256(jws.payload));
  await checkStatementCompact(report, statement, jws.key);
  await checkContent(report, statement, files);
  checkStatus(report, statement, localPolicy);
  checkTimeliness(report, statement);
  checkStaleness(report, statement, now);
  return statement;
}

/** Checks the compact signature with the key that signed the JWS. */
export async function checkStatementCompact(report: ReportBuilder, statement: Statement, key: VerifyKey): Promise<void> {
  const code = await checkCompact(statement.compact, await statementPreimage(statement), key);
  report.require("statement.compact", code === null, prefix(statement, `The compact signature failed with ${code}.`));
}

/** Checks the program, attestations and math. Sets the uncapped coverage when the math holds. */
export async function checkContent(report: ReportBuilder, statement: Statement, files: ProgramFiles): Promise<void> {
  const program = files.program;
  const policy = statement.reconciliation.policy;
  report.require(
    "statement.program",
    statement.programId === program.programId && statement.fintechId === program.fintechId && statement.fintechName === program.fintechName &&
      statement.currency === program.currency && policy.warnFloorBps === program.policy.warnFloorBps &&
      policy.maxReconcilingBps === program.policy.maxReconcilingBps,
    prefix(statement, "The statement differs from the program description."),
  );
  report.coverageBpsUncapped = null;
  const attestations = await checkAttestations(report, statement, files);
  if (attestations !== null) {
    checkMath(report, statement, attestations);
  }
}

async function checkAttestations(report: ReportBuilder, statement: Statement, files: ProgramFiles): Promise<BankAttestation[] | null> {
  const opened: BankAttestation[] = [];
  for (const jws of statement.attestations) {
    const result = await openAttestation(jws, files.bankKeys);
    if ("failure" in result) {
      report.add(result.failure, "fail", prefix(statement, result.detail));
      return null;
    }
    opened.push(result.attestation);
  }
  report.pass("attestation.format", "attestation.signature", "attestation.compact");
  const failure = checkAttestationSet(opened, statement, files.program);
  if (failure === null) {
    report.pass("attestation.binding", "attestation.freshness", "attestation.accounts");
  } else {
    report.add(failure.id, "fail", prefix(statement, failure.detail));
  }
  return opened;
}

async function openAttestation(
  compact: string, bankKeys: KeySet,
): Promise<{ readonly attestation: BankAttestation } | { readonly failure: string; readonly detail: string }> {
  const jws = await verifyJws(compact, "pob-attestation+jws", bankKeys);
  if (!jws.valid) {
    return { failure: jws.code === "format.canonical" ? "attestation.format" : "attestation.signature", detail: jws.detail };
  }
  let attestation: BankAttestation;
  try {
    attestation = parseAttestation(jws.payload);
  } catch (error) {
    if (!(error instanceof PobError)) {
      throw error;
    }
    return { failure: "attestation.format", detail: error.message };
  }
  const code = await checkCompact(attestation.compact, await attestationPreimage(attestation), jws.key);
  return code === null
    ? { attestation }
    : { failure: "attestation.compact", detail: `The compact signature of ${attestation.fboAccountId} failed with ${code}.` };
}

function checkAttestationSet(
  attestations: readonly BankAttestation[], statement: Statement, program: ProgramPublic,
): { readonly id: string; readonly detail: string } | null {
  for (const a of attestations) {
    if (a.programId !== program.programId || a.bankId !== program.bankId || a.currency !== statement.currency) {
      return { id: "attestation.binding", detail: `The attestation of ${a.fboAccountId} is for another program, bank or currency.` };
    }
    if (a.asOf.text !== statement.asOf.text) {
      return { id: "attestation.freshness", detail: `The attestation of ${a.fboAccountId} is for ${a.asOf.text}, not ${statement.asOf.text}.` };
    }
  }
  const attested = attestations.map((a) => a.fboAccountId).sort();
  const declared = [...program.fboAccounts].sort();
  return attested.length === declared.length && attested.every((id, i) => id === declared[i])
    ? null
    : { id: "attestation.accounts", detail: "The attested FBO accounts are not exactly the declared ones." };
}

/** The integer math of spec section 5. */
export function computeReconciliation(
  balances: readonly bigint[], stored: Reconciliation, liabilities: bigint,
): { readonly section: Reconciliation; readonly coverage: number } {
  const attestedCash = balances.reduce(addAmounts, 0n);
  const adds = itemTotal(stored, "adds_to_cash");
  const subtracts = itemTotal(stored, "subtracts_from_cash");
  const adjustedCash = subtractAmounts(addAmounts(attestedCash, adds), subtracts);
  const coverage = liabilities === 0n ? fullBps : bps(adjustedCash, liabilities);
  const itemsTotal = addAmounts(adds, subtracts);
  const reconcilingBps = liabilities === 0n ? 0 : bps(itemsTotal, liabilities);
  return {
    coverage,
    section: {
      attestedCash,
      items: stored.items,
      adjustedCash,
      liabilities,
      receivables: stored.receivables,
      coverageBps: Math.min(coverage, fullBps),
      reconcilingBps,
      status: amountStatus(coverage, reconcilingBps, stored.policy),
      policy: stored.policy,
    },
  };
}

function bps(part: bigint, whole: bigint): number {
  const value = (part * BigInt(fullBps)) / whole;
  return value > BigInt(Number.MAX_SAFE_INTEGER) ? Number.MAX_SAFE_INTEGER : Number(value);
}

/** The status from amounts and policy alone. */
export function amountStatus(coverage: number, reconcilingBps: number, policy: Policy): StatementStatus {
  if (coverage < policy.warnFloorBps) {
    return "FAIL";
  }
  return coverage < fullBps || reconcilingBps > policy.maxReconcilingBps ? "WARN" : "PASS";
}

function checkMath(report: ReportBuilder, statement: Statement, attestations: readonly BankAttestation[]): void {
  const stored = statement.reconciliation;
  try {
    const computed = computeReconciliation(attestations.map((a) => a.ledgerBalance), stored, statement.tree.rootSum);
    const matches = equalBytes(reconciliationBytes(stored), reconciliationBytes(computed.section));
    if (report.require("reconcile.math", matches, prefix(statement, "The reconciliation differs from the recomputed one."))) {
      report.coverageBpsUncapped = computed.coverage;
    }
  } catch (error) {
    if (!(error instanceof PobError && error.code === "amount.overflow")) {
      throw error;
    }
    report.add("reconcile.math", "fail", prefix(statement, "A reconciliation total is out of range."));
  }
}

/** The amount rules under the statement's policy and, if given, under the stricter of it and the local one. */
export function checkStatus(report: ReportBuilder, statement: Statement, localPolicy?: Policy): void {
  const coverage = report.coverageBpsUncapped;
  if (coverage === null) {
    return;
  }
  const section = statement.reconciliation;
  const policy = section.policy;
  const shortfall = section.adjustedCash >= section.liabilities ? 0n : section.liabilities - section.adjustedCash;
  report.add(
    "reconcile.coverage",
    coverage < policy.warnFloorBps ? "fail" : coverage < fullBps ? "warn" : "pass",
    `Coverage is ${coverage} basis points. The shortfall is ${shortfall}.`,
  );
  report.add(
    "reconcile.limit",
    section.reconcilingBps > policy.maxReconcilingBps ? "warn" : "pass",
    `Reconciling items are ${section.reconcilingBps} basis points of liabilities. The limit is ${policy.maxReconcilingBps}.`,
  );
  if (localPolicy === undefined) {
    return;
  }
  const strict = {
    warnFloorBps: Math.max(policy.warnFloorBps, localPolicy.warnFloorBps),
    maxReconcilingBps: Math.min(policy.maxReconcilingBps, localPolicy.maxReconcilingBps),
  };
  const status = amountStatus(coverage, section.reconcilingBps, strict);
  report.add(
    "policy.local",
    status === "PASS" ? "pass" : status === "WARN" ? "warn" : "fail",
    `The status is ${status} with a floor of ${strict.warnFloorBps} and an item limit of ${strict.maxReconcilingBps} basis points.`,
  );
}

/** Whether the statement was published in time. */
export function checkTimeliness(report: ReportBuilder, statement: Statement): void {
  const late = statement.publishedAt.unixSeconds - statement.asOf.unixSeconds > publishLimitSeconds;
  report.add("statement.timeliness", late ? "warn" : "pass", "The statement was published more than 36 hours after its cutoff.");
}

function checkStaleness(report: ReportBuilder, statement: Statement, now: Timestamp): void {
  const early = statement.asOf.unixSeconds > now.unixSeconds;
  const stale = now.unixSeconds - statement.asOf.unixSeconds > staleLimitSeconds;
  report.add("statement.staleness", early || stale ? "warn" : "pass", early ? "The cutoff is in the future." : "The cutoff is more than 72 hours ago.");
}

function prefix(statement: Statement, detail: string): string {
  return `Statement ${statement.log.seq}: ${detail}`;
}
