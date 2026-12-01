/** Every shared test vector must give exactly the report the .NET verifier gives. */
import assert from "node:assert/strict";
import { existsSync, readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { test } from "node:test";
import {
  accountHash, canonicalText, compactKey, leafHash, parseProgram, parseStatement, reportJson, sha256, statementPreimage, toHex, verifyInclusion, verifyLog,
  verifyOnchain, verifyStatement, type VerificationReport,
} from "../src/index.ts";
import { tryBase64Url } from "../src/core.ts";
import { entryBytes, parseAttestation, parseProof } from "../src/formats.ts";
import { attestationPreimage } from "../src/hashing.ts";
import { fileRegistry } from "./registry.ts";

const root = join(import.meta.dirname, "../../../spec/test-vectors/cases");
const names = readdirSync(root).sort();

interface Case {
  readonly kind: "statement" | "inclusion" | "log" | "onchain";
  readonly now: string;
  readonly customer_ref: string;
  readonly quorum: number;
}

const file = (name: string, path: string) => new Uint8Array(readFileSync(join(root, name, path)));
const text = (name: string, path: string) => readFileSync(join(root, name, path), "utf8");
const json = (name: string, path: string) => JSON.parse(text(name, path));

async function verify(name: string): Promise<VerificationReport> {
  const c: Case = json(name, "case.json");
  const read = async (path: string) => (existsSync(join(root, name, "public", path)) ? file(name, join("public", path)) : null);
  if (c.kind === "onchain") {
    return verifyOnchain({ programId: "acme-pay-checking", read, registry: fileRegistry(json(name, "registry.json")), fromSeq: 0, now: c.now });
  }
  if (c.kind === "log") {
    return verifyLog({
      programId: "acme-pay-checking",
      read,
      fromSeq: 0,
      quorum: c.quorum,
      now: c.now,
    });
  }
  const statement = {
    statementJws: text(name, "statement.jws"),
    program: file(name, "program.public.json"),
    fintechJwks: text(name, "fintech.jwks.json"),
    bankJwks: json(name, "bank.jwks.json"),
    now: c.now,
  };
  if (c.kind === "statement") {
    return verifyStatement(statement);
  }
  const cosignatures = existsSync(join(root, name, "cosignatures")) ? readdirSync(join(root, name, "cosignatures")).sort() : [];
  const witnesses: { witness_id: string; jwks: object }[] = json(name, "program.public.json").witnesses;
  return verifyInclusion({
    ...statement,
    proof: file(name, "proof.json"),
    customerRef: c.customer_ref,
    checkpointJws: text(name, "checkpoint.jws"),
    cosignatures: cosignatures.map((path) => text(name, join("cosignatures", path))),
    witnessJwks: Object.fromEntries(witnesses.map((w) => [w.witness_id, w.jwks])),
    quorum: c.quorum,
  });
}

test("there are vectors of every status", () => {
  assert.ok(names.length >= 66);
  for (const status of ["valid", "warn", "fail", "invalid"]) {
    assert.ok(names.some((name) => name.startsWith(`${status}-`)));
  }
});

for (const name of names) {
  test(`report of ${name}`, async () => {
    const report = { ...(await verify(name)), verifier: "pob-test-vectors" };
    assert.equal(reportJson(report), canonicalText(json(name, "expected-report.json")));
  });
}

for (const name of names.filter((n) => existsSync(join(root, n, "expected.json")))) {
  test(`values of ${name}`, async () => {
    const payload = tryBase64Url(text(name, "statement.jws").split(".")[1]!)!;
    const statement = parseStatement(payload);
    const program = parseProgram(file(name, "program.public.json"));
    const expected = json(name, "expected.json");
    const statementId = toHex(await sha256(payload));
    const actual: Record<string, unknown> = {
      program_key: toHex(await compactKey(program.programId)),
      fbo_keys: await Promise.all(program.fboAccounts.map(async (id) => toHex(await compactKey(id)))),
      attestation_digests: await Promise.all(
        statement.attestations.map(async (jws) => toHex(await sha256(await attestationPreimage(parseAttestation(tryBase64Url(jws.split(".")[1]!)!))))),
      ),
      account: toHex(await accountHash(program.programId, json(name, "case.json").customer_ref)),
      root_hash: toHex(statement.tree.rootHash),
      root_sum: String(statement.tree.rootSum),
      tree_size: statement.tree.treeSize,
      receivables: String(statement.reconciliation.receivables),
      statement_digest: toHex(await sha256(await statementPreimage(statement))),
      statement_id: statementId,
      entry_hash: toHex(
        await sha256(entryBytes({ programId: statement.programId, seq: statement.log.seq, asOf: statement.asOf, statementId, prevEntryHash: statement.log.prevEntryHash })),
      ),
    };
    if (!name.startsWith("invalid-")) {
      const proof = parseProof(file(name, "proof.json"));
      actual["salt"] = toHex(proof.salt);
      actual["balance"] = String(proof.balance);
      actual["leaf_index"] = proof.leafIndex;
      actual["leaf_hash"] = toHex(await leafHash(proof.salt, proof.account, proof.balance));
      assert.deepEqual(Object.keys(actual).sort(), Object.keys(expected).sort());
    }
    for (const [key, value] of Object.entries(actual)) {
      assert.deepEqual(value, expected[key], key);
    }
  });
}
