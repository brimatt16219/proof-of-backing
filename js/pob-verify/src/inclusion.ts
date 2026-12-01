/** The full customer check from given inputs: proof, statement, checkpoint and witnesses. */
import { PobError, toHex, tryBase64Url } from "./core.ts";
import { entryBytes, type InclusionProof, parseAttestation, parseProof, type Statement } from "./formats.ts";
import { checkPath, type PathFailure } from "./hashing.ts";
import type { JsonInput } from "./json.ts";
import { KeySet, sha256 } from "./keys.ts";
import { checkQuorum, openCheckpoint, type WitnessKeys } from "./log.ts";
import { checkOnchain, type RegistryReader } from "./onchain.ts";
import { ReportBuilder, type VerificationReport } from "./report.ts";
import { checkStatement, parseFiles, type ProgramFiles, type StatementInput } from "./statement.ts";
import { Timestamp } from "./timestamp.ts";

const pathDetails: Readonly<Record<PathFailure, string>> = {
  "proof.account": "The proof is for another customer.",
  "proof.path_length": "The path length does not match the tree size.",
  "proof.leaf_index": "The leaf index is outside the tree.",
  "proof.overflow": "A sum along the path is out of range.",
  "proof.root_match": "The path does not lead to the statement's root.",
};

/** A customer's proof and everything needed to verify it. */
export interface InclusionInput extends StatementInput {
  /** The proof file. */
  readonly proof: JsonInput;

  /** The customer's own reference, from the app and never from the proof. */
  readonly customerRef: string;

  /** The signed checkpoint of the statement's own log entry. */
  readonly checkpointJws: string;

  /** Co-signatures of the checkpoint, in any order. */
  readonly cosignatures: readonly string[];

  /** The witnesses to trust, by id. */
  readonly witnessJwks: Readonly<Record<string, JsonInput>>;

  /** How many witnesses are needed. 0 skips the check. */
  readonly quorum: number;

  /** The registry to compare the statement with as well. Reading it is the only thing that can use the network. */
  readonly registry?: RegistryReader;
}

/**
 * Verifies a proof, its statement and the checkpoint of its log entry.
 * @throws PobError when the program description or a key set is malformed.
 */
export async function verifyInclusion(input: InclusionInput): Promise<VerificationReport> {
  return (await checkInclusion(input)).report;
}

/** A report and what was read. */
export interface InclusionResult {
  readonly report: VerificationReport;
  readonly statement: Statement | null;
  readonly proof: InclusionProof | null;

  /** The bank's name from its first attestation, or null when the report is INVALID. */
  readonly bankName: string | null;
}

/** Does the same as `verifyInclusion`, and returns what was read. Nothing but the report can be trusted when it is INVALID. */
export async function checkInclusion(
  input: InclusionInput,
): Promise<InclusionResult> {
  const now = Timestamp.fromNow(input.now);
  const report = new ReportBuilder();
  const files = await parseFiles(input);
  const witnesses: WitnessKeys[] = [];
  for (const [witnessId, jwks] of Object.entries(input.witnessJwks)) {
    witnesses.push({ witnessId, keys: await KeySet.parse(jwks) });
  }
  let proof: InclusionProof;
  try {
    proof = parseProof(input.proof);
  } catch (error) {
    if (!(error instanceof PobError)) {
      throw error;
    }
    report.add("proof.format", "fail", error.message);
    return { report: report.build(now), statement: null, proof: null, bankName: null };
  }
  const statement = await checkStatement(report, input.statementJws, files, now, input.localPolicy);
  if (statement !== null) {
    report.require(
      "proof.statement",
      proof.programId === statement.programId && proof.asOf.text === statement.asOf.text && proof.statementId === report.statementId,
      "The proof is for another program, cutoff or statement.",
    );
    report.pass("proof.format");
    const failure = await checkPath(proof, statement.programId, input.customerRef, statement.tree);
    if (failure === null) {
      report.pass(...Object.keys(pathDetails));
    } else {
      report.add(failure, "fail", pathDetails[failure]);
    }
    await checkCheckpoint(report, input, files, statement, witnesses);
    if (input.registry !== undefined) {
      await checkOnchain(report, input.registry, files, statement);
    }
  }
  const built = report.build(now);
  // The attestation was verified, or the report would be INVALID.
  const bankName = built.status === "INVALID" || statement === null ? null : parseAttestation(tryBase64Url(statement.attestations[0]!.split(".")[1]!)!).bankName;
  return { report: built, statement, proof, bankName };
}

async function checkCheckpoint(
  report: ReportBuilder, input: InclusionInput, files: ProgramFiles, statement: Statement, witnesses: readonly WitnessKeys[],
): Promise<void> {
  let checkpoint;
  try {
    checkpoint = await openCheckpoint(input.checkpointJws, statement.programId, files.fintechKeys);
  } catch (error) {
    report.addThrown(error);
    return;
  }
  // The entry is rebuilt from the statement, so a checkpoint for any other entry fails.
  const entry = entryBytes({
    programId: statement.programId,
    seq: statement.log.seq,
    asOf: statement.asOf,
    statementId: report.statementId!,
    prevEntryHash: statement.log.prevEntryHash,
  });
  report.require(
    "log.checkpoint",
    checkpoint.seq === statement.log.seq && checkpoint.entryHash === toHex(await sha256(entry)),
    "The checkpoint is not for the statement's log entry.",
  );
  if (input.quorum > 0) {
    await checkQuorum(report, checkpoint, witnesses, input.cosignatures, input.quorum);
  }
}
