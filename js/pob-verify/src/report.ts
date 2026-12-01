/** Verification reports and the fixed catalog of checks. */
import { PobError } from "./core.ts";
import { canonicalText } from "./json.ts";
import type { Timestamp } from "./timestamp.ts";

/** This verifier's name in reports. */
export const verifierName = "pob-verify-js/0.1.0";

export type CheckKind = "integrity" | "economic" | "advisory";
export type CheckOutcome = "pass" | "warn" | "fail" | "pending_onchain";
export type ReportStatus = "PASS" | "WARN" | "FAIL" | "INVALID";

/** One check that verifiers can report, in report order. */
export const checkCatalog: ReadonlyMap<string, CheckKind> = new Map<string, CheckKind>([
  ["statement.format", "integrity"],
  ["statement.signature", "integrity"],
  ["statement.compact", "integrity"],
  ["statement.program", "integrity"],
  ["attestation.format", "integrity"],
  ["attestation.signature", "integrity"],
  ["attestation.compact", "integrity"],
  ["attestation.binding", "integrity"],
  ["attestation.freshness", "integrity"],
  ["attestation.accounts", "integrity"],
  ["reconcile.math", "integrity"],
  ["reconcile.coverage", "economic"],
  ["reconcile.limit", "advisory"],
  ["policy.local", "economic"],
  ["statement.timeliness", "advisory"],
  ["statement.staleness", "advisory"],
  ["proof.format", "integrity"],
  ["proof.statement", "integrity"],
  ["proof.account", "integrity"],
  ["proof.path_length", "integrity"],
  ["proof.leaf_index", "integrity"],
  ["proof.overflow", "integrity"],
  ["proof.root_match", "integrity"],
  ["log.format", "integrity"],
  ["log.chain", "integrity"],
  ["log.statement", "integrity"],
  ["log.checkpoint", "integrity"],
  ["log.witness_quorum", "integrity"],
  ["log.business_days", "advisory"],
  ["log.posting_gap", "economic"],
  ["escrow.bundle_hash", "integrity"],
  ["escrow.decrypt", "integrity"],
  ["escrow.accounts_unique", "integrity"],
  ["escrow.totals", "integrity"],
  ["escrow.root_match", "integrity"],
  ["chain.program", "integrity"],
  ["chain.statement_match", "integrity"],
  ["chain.sequence", "integrity"],
  ["chain.finality", "advisory"],
]);

/** The result of one check. */
export interface CheckResult {
  readonly id: string;
  readonly result: CheckOutcome;
  readonly detail: string;
}

/** A verification report. Its members are named as in the JSON format. */
export interface VerificationReport {
  readonly v: "pob/0.1";
  readonly typ: "pob.verification-report";
  readonly program_id: string | null;
  readonly as_of: string | null;
  readonly statement_id: string | null;
  readonly checks: readonly CheckResult[];
  readonly coverage_bps_uncapped: number | null;
  readonly status: ReportStatus;
  readonly verified_at: string;
  readonly verifier: string;
}

/** The canonical JSON text of a report. */
export function reportJson(report: VerificationReport): string {
  return canonicalText({ ...report, checks: report.checks.map((check) => ({ ...check })) });
}

const severity: Readonly<Record<CheckOutcome, number>> = { pass: 0, pending_onchain: 1, warn: 2, fail: 3 };
const statuses: readonly ReportStatus[] = ["PASS", "WARN", "FAIL", "INVALID"];

/** Collects check results. Each check appears once, with its worst result. */
export class ReportBuilder {
  readonly #results = new Map<string, CheckResult>();
  programId: string | null = null;
  asOf: Timestamp | null = null;
  statementId: string | null = null;
  coverageBpsUncapped: number | null = null;

  /** Records a result. A worse result replaces a better one; the first of equal results stays. */
  add(id: string, result: CheckOutcome, detail = ""): void {
    const existing = this.#results.get(id);
    if (existing === undefined || severity[result] > severity[existing.result]) {
      this.#results.set(id, { id, result, detail: result === "pass" ? "" : detail });
    }
  }

  /** Records passes. */
  pass(...ids: readonly string[]): void {
    for (const id of ids) {
      this.add(id, "pass");
    }
  }

  /** Records a pass, or a failure with its detail. */
  require(id: string, passed: boolean, detail: string): boolean {
    this.add(id, passed ? "pass" : "fail", detail);
    return passed;
  }

  /** Records a failure that was thrown with a check id as its code. Any other error is thrown again. */
  addThrown(error: unknown): void {
    if (!(error instanceof PobError) || !checkCatalog.has(error.code)) {
      throw error;
    }
    this.add(error.code, "fail", error.message);
  }

  build(now: Timestamp): VerificationReport {
    const checks = [...checkCatalog.keys()].flatMap((id) => this.#results.get(id) ?? []);
    if (checks.length !== this.#results.size) {
      throw new PobError("format.schema", "A reported check is not in the catalog.");
    }
    return {
      v: "pob/0.1",
      typ: "pob.verification-report",
      program_id: this.programId,
      as_of: this.asOf?.text ?? null,
      statement_id: this.statementId,
      checks,
      coverage_bps_uncapped: this.coverageBpsUncapped,
      status: statuses[Math.max(0, ...checks.map(effect))]!,
      verified_at: now.text,
      verifier: verifierName,
    };
  }
}

/** What a result does to the status, as an index into the statuses. */
function effect(check: CheckResult): number {
  const kind = checkCatalog.get(check.id);
  if (check.result === "pass" || (check.result === "pending_onchain" && check.id === "chain.finality")) {
    return 0;
  }
  if (check.result === "fail" && kind === "integrity") {
    return 3;
  }
  if (check.result === "fail" && kind === "economic") {
    return 2;
  }
  if (check.result === "warn" && kind !== "integrity") {
    return 1;
  }
  throw new PobError("format.schema", `Check "${check.id}" cannot have result ${check.result}.`);
}
