/** Comparison of published files with the registry (spec section 6). Reading the chain is left to a `RegistryReader`. */
import { ascii, type Bytes, concat, PobError, toHex } from "./core.ts";
import { parseStatement, type Policy, type Statement, type StatementStatus } from "./formats.ts";
import { compactKey, statementPreimage } from "./hashing.ts";
import { type KeySet, sha256, verifyJws } from "./keys.ts";
import { missedBusinessDays, postingGap, readProgramFiles, type ReadFile } from "./log.ts";
import { ReportBuilder, type VerificationReport } from "./report.ts";
import type { ProgramFiles } from "./statement.ts";
import { Timestamp } from "./timestamp.ts";

const fullBps = 10000;

/** A program as the registry stores it. Bytes are lowercase hex without a prefix. */
export interface OnchainProgram {
  readonly registryId: string;
  readonly programKey: string;
  readonly fintechKeyThumbprint: string;
  readonly bankId: string;

  /** The thumbprint of the bank's current key. */
  readonly bankKeyThumbprint: string;
  readonly policy: Policy;

  /** The FBO keys, ascending. */
  readonly fboKeys: readonly string[];

  /** The number of accepted statements. */
  readonly count: number;
}

/** An accepted statement as the registry stores it. */
export interface OnchainStatement {
  readonly seq: number;
  readonly digest: string;
  readonly rootHash: string;
  readonly rootSum: bigint;
  readonly treeSize: number;
  readonly asOfUnix: number;
  readonly postedAtUnix: number;
  readonly coverageBps: number;
  readonly status: StatementStatus;
}

/** Reads the registry. Implementations only make the calls a verifier asks for. */
export interface RegistryReader {
  /** Reads a program, or returns null when it is not registered. */
  findProgram(registryId: string): Promise<OnchainProgram | null>;

  /** Reads an accepted statement, or returns null. With `finalized` only final blocks count. */
  findStatement(registryId: string, seq: number, finalized: boolean): Promise<OnchainStatement | null>;
}

/** Published files to compare with the registry. */
export interface OnchainInput {
  readonly programId: string;

  /** Reads the public folder, such as `statements/0.jws`. */
  readonly read: ReadFile;

  readonly registry: RegistryReader;

  /** The first position to check. */
  readonly fromSeq: number;

  /** The time of the check. A string keeps its written offset. */
  readonly now: Date | string;
}

/** The onchain id of a bank whose first key has these coordinates. */
export async function bankIdOf(x: Bytes, y: Bytes): Promise<Bytes> {
  return sha256(concat(new TextEncoder().encode("pob/0.1/bank"), new Uint8Array(1), x, y));
}

/** The id of a program in a registry. */
export async function registryIdOf(programId: string, fintechX: Bytes, fintechY: Bytes, bankId: Bytes): Promise<Bytes> {
  return sha256(concat(new TextEncoder().encode("pob/0.1/program"), new Uint8Array(1), await compactKey(programId), fintechX, fintechY, bankId));
}

/**
 * Checks every accepted statement against the published files, and reports gaps and finality.
 * @throws PobError when the program description or keys cannot be read, or the chain cannot be reached.
 */
export async function verifyOnchain(input: OnchainInput): Promise<VerificationReport> {
  const now = Timestamp.fromNow(input.now);
  const report = new ReportBuilder();
  report.programId = input.programId;
  const files = await readProgramFiles(input.read);
  if (files.program.programId !== input.programId) {
    throw new PobError("chain.program", `The public files are for ${files.program.programId}, not ${input.programId}.`);
  }
  const program = await findProgram(report, input.registry, input.programId, files);
  if (program === null) {
    return report.build(now);
  }
  let latest: { readonly statement: Statement; readonly id: string } | null = null;
  for (let seq = input.fromSeq; seq < program.count; seq++) {
    latest = await checkPosted(report, input, files.fintechKeys, program, seq);
  }
  report.pass("chain.sequence");
  if (latest !== null) {
    const { asOf } = latest.statement;
    report.asOf = asOf;
    report.statementId = latest.id;
    postingGap(report, missedBusinessDays(asOf.dayNumber(), now.dayNumber(asOf.offsetSeconds)));
  }
  if ((await input.read(`statements/${program.count}.jws`)) !== null) {
    report.add("chain.finality", "pending_onchain", notPosted(program.count));
  }
  if (program.count > 0) {
    await checkFinality(report, input.registry, program, program.count - 1);
  }
  return report.build(now);
}

/** Compares one statement with the registry. A statement after the last posted one is pending. */
export async function checkOnchain(report: ReportBuilder, registry: RegistryReader, files: ProgramFiles, statement: Statement): Promise<void> {
  const program = await findProgram(report, registry, statement.programId, files);
  if (program === null) {
    return;
  }
  const { seq } = statement.log;
  const onchain = await registry.findStatement(program.registryId, seq, false);
  if (onchain === null) {
    if (seq >= program.count) {
      report.add("chain.finality", "pending_onchain", notPosted(seq));
    } else {
      report.add("chain.statement_match", "fail", `Statement ${seq} is not onchain.`);
    }
    return;
  }
  report.require("chain.statement_match", await matches(statement, onchain, seq), differs(seq));
  await checkFinality(report, registry, program, seq);
}

/** Finds the program by trying every published key pair, and compares it with the description. */
async function findProgram(report: ReportBuilder, registry: RegistryReader, programId: string, files: ProgramFiles): Promise<OnchainProgram | null> {
  const id = "chain.program";
  const found: OnchainProgram[] = [];
  for (const fintech of files.fintechKeys.all()) {
    for (const bank of files.bankKeys.all()) {
      const registryId = toHex(await registryIdOf(programId, fintech.x, fintech.y, await bankIdOf(bank.x, bank.y)));
      const program = await registry.findProgram(registryId);
      if (program !== null) {
        found.push(program);
      }
    }
  }
  const [program] = found;
  if (program === undefined || found.length > 1) {
    const problem = program === undefined ? "is not registered" : "is registered more than once";
    report.add(id, "fail", `Program ${programId} ${problem} with the published keys.`);
    return null;
  }
  const expected = files.program;
  report.require(id, program.programKey === toHex(await compactKey(expected.programId)), "The registered program key differs.");
  report.require(id, files.bankKeys.find(program.bankKeyThumbprint) !== undefined, "The bank's onchain key is not in its published JWKS.");
  report.require(
    id,
    program.policy.warnFloorBps === expected.policy.warnFloorBps && program.policy.maxReconcilingBps === expected.policy.maxReconcilingBps,
    "The registered policy differs from the published one.",
  );
  const fboKeys = (await Promise.all(expected.fboAccounts.map(async (account) => toHex(await compactKey(account))))).sort();
  report.require(
    id,
    program.fboKeys.length === fboKeys.length && program.fboKeys.every((key, i) => key === fboKeys[i]),
    "The registered FBO accounts differ from the published ones.",
  );
  return program;
}

async function checkPosted(
  report: ReportBuilder, input: OnchainInput, fintechKeys: KeySet, program: OnchainProgram, seq: number,
): Promise<{ readonly statement: Statement; readonly id: string } | null> {
  const onchain = await input.registry.findStatement(program.registryId, seq, false);
  if (onchain === null) {
    report.add("chain.sequence", "fail", `Statement ${seq} is missing onchain.`);
    return null;
  }
  const file = await input.read(`statements/${seq}.jws`);
  if (file === null) {
    report.add("chain.sequence", "fail", `Statement ${seq} is onchain but not published.`);
    return null;
  }
  const jws = await verifyJws(ascii(file), "pob-statement+jws", fintechKeys);
  if (!jws.valid) {
    report.add("statement.signature", "fail", `Statement ${seq}: ${jws.detail}`);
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
    report.add("statement.format", "fail", `Statement ${seq}: ${error.message}`);
    return null;
  }
  report.require("chain.statement_match", await matches(statement, onchain, seq), differs(seq));
  if (seq === program.count - 1) {
    addStatus(report, onchain);
  }
  return { statement, id: toHex(await sha256(jws.payload)) };
}

async function matches(statement: Statement, onchain: OnchainStatement, seq: number): Promise<boolean> {
  return (
    statement.log.seq === seq &&
    onchain.digest === toHex(await sha256(await statementPreimage(statement))) &&
    onchain.rootHash === toHex(statement.tree.rootHash) &&
    onchain.rootSum === statement.tree.rootSum &&
    onchain.treeSize === statement.tree.treeSize &&
    onchain.asOfUnix === statement.asOf.unixSeconds &&
    onchain.coverageBps === statement.reconciliation.coverageBps &&
    onchain.status === statement.reconciliation.status
  );
}

function addStatus(report: ReportBuilder, onchain: OnchainStatement): void {
  const covered = onchain.coverageBps >= fullBps;
  report.add(
    "reconcile.coverage",
    onchain.status === "FAIL" ? "fail" : covered ? "pass" : "warn",
    `Onchain coverage is ${onchain.coverageBps} basis points.`,
  );
  report.add("reconcile.limit", onchain.status === "WARN" && covered ? "warn" : "pass", "Reconciling items are above the policy limit.");
}

async function checkFinality(report: ReportBuilder, registry: RegistryReader, program: OnchainProgram, seq: number): Promise<void> {
  const final = await registry.findStatement(program.registryId, seq, true);
  report.add("chain.finality", final === null ? "pending_onchain" : "pass", `Statement ${seq} is not final yet.`);
}

function notPosted(seq: number): string {
  return `Statement ${seq} is published but not posted yet.`;
}

function differs(seq: number): string {
  return `Statement ${seq} differs from the published one.`;
}
