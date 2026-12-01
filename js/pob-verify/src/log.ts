/** The file log: links, statements, checkpoints, gaps and witnesses (spec section 6). */
import { ascii, equalBytes, PobError, toHex } from "./core.ts";
import {
  type Checkpoint, cosignatureBytes, entryBytes, type LogEntry, parseCheckpoint, parseEntry, parseStatement, type Policy, type Statement, zeroHash,
} from "./formats.ts";
import { statementPreimage } from "./hashing.ts";
import { KeySet, sha256, verifyJws, type VerifyKey } from "./keys.ts";
import { ReportBuilder, type VerificationReport } from "./report.ts";
import { checkContent, checkStatementCompact, checkStatus, checkTimeliness, parseFiles, type ProgramFiles } from "./statement.ts";
import { Timestamp } from "./timestamp.ts";

const failAfterMissedDays = 3;

/** Reads a file of a program's public folder, or returns null when it does not exist. */
export type ReadFile = (path: string) => Promise<Uint8Array | null>;

/** A log to verify. */
export interface LogInput {
  readonly programId: string;

  /** Reads the public folder, such as `log/entries/0.json`. */
  readonly read: ReadFile;

  /** The first position. Earlier entries are taken as they are. */
  readonly fromSeq: number;

  /** How many listed witnesses must have co-signed the newest checkpoint. 0 skips the check. */
  readonly quorum: number;

  /** The time of the check. A string keeps its written offset. */
  readonly now: Date | string;

  /** The verifier's own policy. The stricter value of each rule applies. */
  readonly localPolicy?: Policy;
}

/** A trusted witness with its keys. */
export interface WitnessKeys {
  readonly witnessId: string;
  readonly keys: KeySet;
}

interface LogLink {
  readonly seq: number;
  readonly entryHash: string;
  readonly asOf: Timestamp;
  readonly statementDigest: string;
}

interface LogDay {
  readonly link: LogLink;
  readonly statement: Statement;
  readonly key: VerifyKey;
}

/**
 * Walks a program's file log. Every statement must be sound. Coverage, limits and timeliness are reported for the newest one.
 * @throws PobError when the program description or keys cannot be read.
 */
export async function verifyLog(input: LogInput): Promise<VerificationReport> {
  const now = Timestamp.fromNow(input.now);
  const report = new ReportBuilder();
  report.programId = input.programId;
  const files = await readProgramFiles(input.read);
  if (!report.require("statement.program", files.program.programId === input.programId, `The public files are for ${files.program.programId}.`)) {
    return report.build(now);
  }
  const witnesses = await listedWitnesses(files);
  try {
    const latest = await openCheckpoint(ascii(await required(input.read, "checkpoints/latest.jws")), input.programId, files.fintechKeys);
    const last = await walk(report, input, files, latest);
    const { asOf } = last.statement;
    report.asOf = asOf;
    report.statementId = last.statementId;
    checkStatus(report, last.statement, input.localPolicy);
    checkTimeliness(report, last.statement);
    postingGap(report, missedBusinessDays(asOf.dayNumber(), now.dayNumber(asOf.offsetSeconds)));
    if (input.quorum > 0) {
      const found: string[] = [];
      for (const witness of witnesses) {
        const file = await input.read(`cosignatures/${latest.seq}/${witness.witnessId}.jws`);
        if (file !== null) {
          found.push(ascii(file));
        }
      }
      await checkQuorum(report, latest, witnesses, found, input.quorum);
    }
  } catch (error) {
    report.addThrown(error);
  }
  return report.build(now);
}

/** Reads the program description and keys of a public folder. */
export async function readProgramFiles(read: ReadFile): Promise<ProgramFiles> {
  return parseFiles({
    program: await required(read, "program.public.json"),
    fintechJwks: await required(read, "keys/fintech.jwks.json"),
    bankJwks: await required(read, "keys/bank.jwks.json"),
  });
}

/** Reports a program that stopped posting: a warning after one missed business day, a failure after three. */
export function postingGap(report: ReportBuilder, missed: number): void {
  report.add("log.posting_gap", missed >= failAfterMissedDays ? "fail" : missed > 0 ? "warn" : "pass", `${missed} business days passed without a statement.`);
}

/** The program's listed witnesses. */
export async function listedWitnesses(files: ProgramFiles): Promise<WitnessKeys[]> {
  const witnesses: WitnessKeys[] = [];
  for (const { witnessId, jwks } of files.program.witnesses) {
    witnesses.push({ witnessId, keys: await KeySet.fromJson(jwks) });
  }
  return witnesses;
}

/** Verifies and parses a checkpoint of a program. Throws with the code `log.checkpoint`. */
export async function openCheckpoint(jws: string, programId: string, keys: KeySet): Promise<Checkpoint> {
  const result = await verifyJws(jws, "pob-checkpoint+jws", keys);
  if (!result.valid) {
    throw new PobError("log.checkpoint", `The checkpoint is not valid: ${result.detail}`);
  }
  const checkpoint = rethrow("log.checkpoint", "The checkpoint is malformed", () => parseCheckpoint(result.payload));
  if (checkpoint.programId !== programId) {
    throw new PobError("log.checkpoint", "The checkpoint is for another program.");
  }
  return checkpoint;
}

/** Counts distinct witness keys with a valid co-signature of exactly this checkpoint. */
export async function checkQuorum(
  report: ReportBuilder, checkpoint: Checkpoint, witnesses: readonly WitnessKeys[], cosignatures: readonly string[], needed: number,
): Promise<void> {
  const signers = new Set<string>();
  for (const { witnessId, keys } of witnesses) {
    const expected = cosignatureBytes(checkpoint, witnessId);
    for (const jws of cosignatures) {
      const result = await verifyJws(jws, "pob-cosignature+jws", keys);
      if (result.valid && equalBytes(result.payload, expected)) {
        signers.add(result.key.kid);
        break;
      }
    }
  }
  report.require(
    "log.witness_quorum",
    signers.size >= needed,
    `${signers.size} of ${needed} required witnesses co-signed checkpoint ${checkpoint.seq}.`,
  );
}

/** Counts Mondays to Fridays strictly between two day numbers. */
export function missedBusinessDays(from: number, to: number): number {
  const days = to - from - 1;
  if (days <= 0) {
    return 0;
  }
  let count = Math.floor(days / 7) * 5;
  for (let i = 1; i <= days % 7; i++) {
    // Day 0, the first of January 1970, was a Thursday.
    const weekday = (from + i + 4) % 7;
    if (weekday !== 0 && weekday !== 6) {
      count++;
    }
  }
  return count;
}

async function required(read: ReadFile, path: string): Promise<Uint8Array> {
  const file = await read(path);
  if (file === null) {
    throw new PobError("public.missing", `The public file ${path} is missing.`);
  }
  return file;
}

async function walk(
  report: ReportBuilder, input: LogInput, files: ProgramFiles, latest: Checkpoint,
): Promise<{ readonly statement: Statement; readonly statementId: string }> {
  if (input.fromSeq > latest.seq) {
    throw new PobError("log.chain", `The log ends at ${latest.seq}, before the requested start ${input.fromSeq}.`);
  }
  let link = input.fromSeq > 0 ? (await readDay(input, files, input.fromSeq - 1, null)).link : null;
  let last: LogDay & { readonly statementId: string };
  let seq = input.fromSeq;
  do {
    last = await readDay(input, files, seq, link);
    const missed = link === null ? 0 : missedBusinessDays(link.asOf.dayNumber(), last.link.asOf.dayNumber());
    report.add("log.business_days", missed > 0 ? "warn" : "pass", `${missed} business days are missing before entry ${seq}.`);
    await checkStatementCompact(report, last.statement, last.key);
    await checkContent(report, last.statement, files);
    link = last.link;
    seq++;
  } while (seq <= latest.seq);
  report.pass("statement.format", "statement.signature", "log.format", "log.chain", "log.statement", "log.checkpoint");
  report.require("log.checkpoint", link.entryHash === latest.entryHash, "The newest checkpoint does not match the log.");
  return last;
}

/** Reads one day and checks its entry, link, statement and checkpoint. Throws with a check id as the code. */
async function readDay(input: LogInput, files: ProgramFiles, seq: number, previous: LogLink | null): Promise<LogDay & { readonly statementId: string }> {
  const entry = await readEntry(input, seq);
  checkLink(entry, seq, previous);
  const { statement, key } = await readStatement(input, files, entry);
  if (previous !== null && statement.log.prevStatementDigest !== previous.statementDigest) {
    throw new PobError("log.statement", `Statement ${seq} does not name the digest of the statement before it.`);
  }
  if (seq === 0 && statement.log.prevStatementDigest !== zeroHash) {
    throw new PobError("log.statement", "Statement 0 must have an empty previous digest.");
  }
  const entryHash = toHex(await sha256(entryBytes(entry)));
  const file = await input.read(`checkpoints/${seq}.jws`);
  if (file === null) {
    throw new PobError("log.checkpoint", `Checkpoint ${seq} is missing.`);
  }
  const checkpoint = await openCheckpoint(ascii(file), input.programId, files.fintechKeys);
  if (checkpoint.seq !== seq || checkpoint.entryHash !== entryHash) {
    throw new PobError("log.checkpoint", `Checkpoint ${seq} does not match the log entry.`);
  }
  const statementDigest = toHex(await sha256(await statementPreimage(statement)));
  return { link: { seq, entryHash, asOf: entry.asOf, statementDigest }, statement, statementId: entry.statementId, key };
}

async function readEntry(input: LogInput, seq: number): Promise<LogEntry> {
  const file = await input.read(`log/entries/${seq}.json`);
  if (file === null) {
    throw new PobError("log.format", `Log entry ${seq} is missing.`);
  }
  const entry = rethrow("log.format", `Log entry ${seq} is malformed`, () => parseEntry(file));
  if (entry.seq !== seq || entry.programId !== input.programId) {
    throw new PobError("log.format", `Log entry ${seq} is for another program or position.`);
  }
  return entry;
}

function checkLink(entry: LogEntry, seq: number, previous: LogLink | null): void {
  if (seq === 0 && entry.prevEntryHash !== zeroHash) {
    throw new PobError("log.chain", "Log entry 0 must have an empty previous hash.");
  }
  if (previous === null) {
    return;
  }
  if (entry.prevEntryHash !== previous.entryHash) {
    throw new PobError("log.chain", `Log entry ${seq} does not link to the one before it.`);
  }
  if (entry.asOf.unixSeconds <= previous.asOf.unixSeconds) {
    throw new PobError("log.chain", `The cutoff of log entry ${seq} is not after the one before it.`);
  }
}

async function readStatement(input: LogInput, files: ProgramFiles, entry: LogEntry): Promise<{ readonly statement: Statement; readonly key: VerifyKey }> {
  const name = `Statement ${entry.seq}`;
  const file = await input.read(`statements/${entry.seq}.jws`);
  if (file === null) {
    throw new PobError("log.statement", `${name} is missing.`);
  }
  const jws = await verifyJws(ascii(file), "pob-statement+jws", files.fintechKeys);
  if (!jws.valid) {
    throw new PobError(jws.code === "format.canonical" ? "statement.format" : "statement.signature", `${name}: ${jws.detail}`);
  }
  const statement = rethrow("statement.format", name, () => parseStatement(jws.payload));
  try {
    await statementPreimage(statement);
  } catch (error) {
    throw asCheck(error, "statement.format", name);
  }
  const matches =
    toHex(await sha256(jws.payload)) === entry.statementId && statement.programId === entry.programId && statement.asOf.text === entry.asOf.text &&
    statement.log.seq === entry.seq && statement.log.prevEntryHash === entry.prevEntryHash;
  if (!matches) {
    throw new PobError("log.statement", `${name} is not the one in the log entry.`);
  }
  return { statement, key: jws.key };
}

/** Runs a parser and reports its failure under a check id. */
function rethrow<T>(code: string, name: string, parse: () => T): T {
  try {
    return parse();
  } catch (error) {
    throw asCheck(error, code, name);
  }
}

function asCheck(error: unknown, code: string, name: string): unknown {
  return error instanceof PobError ? new PobError(code, `${name}: ${error.message}`) : error;
}
