/** Behavior that the shared vectors do not reach. */
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  checkInclusion, type InclusionInput, type LogInput, PobError, type Policy, verifyInclusion, verifyLog, verifyOnchain, verifyStatement, type VerificationReport,
} from "../src/index.ts";
import { utf8 } from "../src/core.ts";
import { checkPath } from "../src/hashing.ts";
import { parseProof } from "../src/formats.ts";
import { KeySet, verifyJws } from "../src/keys.ts";
import { missedBusinessDays } from "../src/log.ts";
import { checkCatalog, ReportBuilder } from "../src/report.ts";
import { Timestamp } from "../src/timestamp.ts";
import { inner, kidOf, type Payload, payloadOf, readJson, readLog, readText, signAttestation, signBytes, signJws, signStatement } from "./forge.ts";
import { fileRegistry, type RegistryFile } from "./registry.ts";

const vector = "valid-three-customers";
const now = "2026-01-16T07:30:00-05:00";
const statementPayload = () => payloadOf(readText(vector, "statement.jws"));

function input(changes: Partial<InclusionInput> = {}): InclusionInput {
  return {
    statementJws: readText(vector, "statement.jws"),
    program: readText(vector, "program.public.json"),
    fintechJwks: readText(vector, "fintech.jwks.json"),
    bankJwks: readText(vector, "bank.jwks.json"),
    proof: readJson(vector, "proof.json"),
    customerRef: "cus_000001",
    checkpointJws: readText(vector, "checkpoint.jws"),
    cosignatures: [],
    witnessJwks: {},
    quorum: 0,
    now,
    ...changes,
  };
}

function failures(report: VerificationReport): string[] {
  return report.checks.filter((check) => check.result === "fail").map((check) => check.id);
}

async function statementFailures(statementJws: string): Promise<string[]> {
  return failures(await verifyStatement({ ...input(), statementJws }));
}

const check = (report: VerificationReport, id: string) => report.checks.find((c) => c.id === id);

test("a balance and the statement are returned with the report", async () => {
  const result = await checkInclusion(input());
  assert.equal(result.report.status, "PASS");
  assert.equal(result.proof?.balance, 125000n);
  assert.equal(result.statement?.fintechName, "Acme Pay");
  assert.equal(result.bankName, "Example Bank, N.A.");
  assert.equal((await checkInclusion(input({ customerRef: "cus_000003" }))).bankName, null);
  assert.equal(result.report.verifier, "pob-verify-js/0.1.0");
  const malformed = await checkInclusion(input({ proof: "{}" }));
  assert.deepEqual([malformed.statement, malformed.proof, malformed.report.status, malformed.report.program_id], [null, null, "INVALID", null]);
});

test("any changed byte of a proof fails", async () => {
  const good = utf8(readText(vector, "proof.json"));
  for (let i = 0; i < good.length; i++) {
    const proof = Uint8Array.from(good);
    proof[i]! ^= 1;
    assert.equal((await verifyInclusion(input({ proof }))).status, "INVALID", `byte ${i}`);
  }
});

test("malformed proof members are refused", async () => {
  const good = readJson(vector, "proof.json");
  const cases: [string, unknown, string][] = [
    ["v", "pob/0.2", 'pob.inclusion-proof.v must be "pob/0.1".'],
    ["typ", "pob.statement", 'pob.inclusion-proof.typ must be "pob.inclusion-proof".'],
    ["program_id", "a b", "must be 1 to 64 letters"],
    ["program_id", 1, "pob.inclusion-proof.program_id must be a string."],
    ["as_of", "today", "RFC 3339"],
    ["acct", "AA", "must be 64 lowercase hex characters"],
    ["balance", "01", "canonical amount"],
    ["balance", 1, "must be a string"],
    ["leaf_index", -1, "must be an integer from 0 to 16777215"],
    ["leaf_index", 1.5, "must be an integer"],
    ["leaf_index", 16777216, "must be an integer"],
    ["leaf_index", "0", "must be an integer"],
    ["path", {}, "must be an array of 0 to 24 items"],
    ["path", Array(25).fill({}), "must be an array of 0 to 24 items"],
    ["path", [1], "pob.inclusion-proof.path[0] must be an object."],
    ["path", [{ hash: "0".repeat(64) }], "pob.inclusion-proof.path[0].sum is required."],
    ["path", [{ hash: "0".repeat(64), sum: "1", x: 1 }], "pob.inclusion-proof.path[0].x is not allowed."],
  ];
  for (const [name, value, message] of cases) {
    const report = await verifyInclusion(input({ proof: { ...good, [name]: value } }));
    assert.deepEqual(failures(report), ["proof.format"]);
    assert.ok(check(report, "proof.format")!.detail.includes(message), `${name}: ${check(report, "proof.format")!.detail}`);
  }
  const array = await verifyInclusion(input({ proof: "[]" }));
  assert.equal(check(array, "proof.format")!.detail, "pob.inclusion-proof must be an object.");
  const broken = await verifyInclusion(input({ proof: "{" }));
  assert.equal(check(broken, "proof.format")!.detail, "The text is not valid JSON.");
});

test("malformed statement members are refused", async () => {
  const good = statementPayload();
  const r = inner(good, "reconciliation");
  const changed: Payload[] = [
    { ...good, currency: "usd" },
    { ...good, fintech_name: "" },
    { ...good, fintech_name: "a\u0007" },
    { ...good, attestations: [] },
    { ...good, attestations: ["x"] },
    { ...good, attestations: [1] },
    { ...good, tree: { ...inner(good, "tree"), tree_size: 3 } },
    { ...good, tree: { ...inner(good, "tree"), root_sum: "4611686018427387904" } },
    { ...good, escrow: { ...inner(good, "escrow"), recipient_kid: "x" } },
    { ...good, published_at: "2026-01-14T00:00:00-05:00" },
    { ...good, reconciliation: { ...r, status: "NONE" } },
    { ...good, reconciliation: { ...r, coverage_bps: 10001 } },
    { ...good, reconciliation: { ...r, reconciling_items: [{ kind: "gift", direction: "adds_to_cash", amount: "1", note: "" }] } },
    { ...good, compact: 1 },
    { ...good, compact: { ...inner(good, "compact"), r: "x" } },
    { ...good, compact: { ...inner(good, "compact"), t: "0".repeat(64) } },
    { ...good, compact: { r: inner(good, "compact")["r"]! } },
  ];
  for (const payload of changed) {
    assert.deepEqual(await statementFailures(signJws("pob-statement+jws", payload)), ["statement.format"]);
  }
  const huge = { kind: "other", direction: "adds_to_cash", amount: "4611686018427387903", note: "" };
  const overflow = { ...good, reconciliation: { ...r, reconciling_items: [huge, huge] } };
  const report = await verifyStatement({ ...input(), statementJws: signJws("pob-statement+jws", overflow) });
  assert.equal(check(report, "statement.format")!.detail, "Amount addition exceeds 2^62 - 1.");
});

test("JWS outside the profile is refused", async () => {
  const payload = utf8("{}");
  const kid = kidOf("fintech");
  const keys = await KeySet.parse(readText(vector, "fintech.jwks.json"));
  const detail = async (jws: string) => {
    const result = await verifyJws(jws, "t", keys);
    return result.valid ? "valid" : result.detail;
  };
  assert.equal(await detail(signBytes({ alg: "ES256", kid, typ: "t" }, payload, "fintech")), "valid");
  assert.equal(await detail(signBytes({ alg: "none", kid, typ: "t" }, payload, "fintech")), "alg must be ES256.");
  assert.equal(await detail(signBytes({ alg: "ES256", typ: "t" }, payload, "fintech")), "kid is required.");
  assert.equal(await detail(signBytes({ alg: "ES256", kid: "", typ: "t" }, payload, "fintech")), "kid is required.");
  assert.equal(await detail(signBytes({ alg: "ES256", kid, typ: 1 }, payload, "fintech")), 'Header member "typ" must be a string.');
  assert.equal(await detail(signBytes({ alg: "ES256", crit: "x", kid, typ: "t" }, payload, "fintech")), 'Header member "crit" is not allowed.');
  assert.equal(await detail(signBytes([], payload, "fintech")), "The protected header must be a JSON object.");
  assert.equal(await detail(signBytes({ alg: "ES256", kid, typ: "t" }, payload, "stranger")), "The signature does not verify.");
  const good = signBytes({ alg: "ES256", kid, typ: "t" }, payload, "fintech");
  assert.equal(await detail(`${good}AAAA`), "The signature does not verify.");
  assert.equal(await detail(`${good}.x`), "A JWS compact string has exactly three non-empty segments.");
  assert.equal(await detail(good.replace(".", "..")), "A JWS compact string has exactly three non-empty segments.");
  assert.equal(await detail(`${good}=`), "Each JWS segment must be canonical unpadded base64url.");
  assert.equal(await detail(`eyB9.${good.split(".").slice(1).join(".")}`), "The protected header must be canonical JSON.");
});

test("key sets outside the profile are refused", async () => {
  const good: Payload = (readJson(vector, "bank.jwks.json")["keys"] as Payload[])[0]!;
  const { kid: _, ...noKid } = good;
  assert.ok((await KeySet.parse({ keys: [noKid] })).find(good["kid"] as string));
  const cases: [unknown, string][] = [
    [[], "A JWKS must be a JSON object."],
    [{ keys: [], x: 1 }, 'Unknown JWKS member "x".'],
    [{}, 'A JWKS must have a "keys" array.'],
    [{ keys: {} }, 'A JWKS must have a "keys" array.'],
    [{ keys: [1] }, "A JWK must be a JSON object."],
    [{ keys: [good, good] }, "A JWKS must not list the same key twice."],
    [{ keys: [{ ...good, d: "x" }] }, "private key material"],
    [{ keys: [{ ...good, x5c: "x" }] }, 'Unknown JWK member "x5c".'],
    [{ keys: [{ ...good, use: 1 }] }, 'JWK member "use" must be a string.'],
    [{ keys: [{ ...good, kty: "RSA" }] }, "Only EC P-256 keys are supported."],
    [{ keys: [{ ...good, crv: "P-384" }] }, "Only EC P-256 keys are supported."],
    [{ keys: [{ kty: "EC", crv: "P-256", x: good["x"] }] }, "A JWK must have x and y."],
    [{ keys: [{ ...good, x: "AA" }] }, "x and y must be canonical base64url of 32 bytes."],
    [{ keys: [{ ...good, alg: "ES384" }] }, "alg must be ES256."],
    [{ keys: [{ ...good, use: "enc" }] }, "use must be sig."],
    [{ keys: [{ ...good, kid: "other" }] }, "thumbprint"],
    [{ keys: [{ ...noKid, x: good["y"] }] }, "The JWK is not a valid P-256 public key."],
  ];
  for (const [value, message] of cases) {
    await assert.rejects(KeySet.parse(value as object), (error) => error instanceof PobError && error.code === "format.jwk" && error.message.includes(message), message);
  }
});

test("program descriptions are read strictly", async () => {
  const good = readJson(vector, "program.public.json");
  const witness = { witness_id: "w1", jwks: { keys: [] } };
  for (const program of [
    { ...good, bank: { ...inner(good, "bank"), fbo_accounts: ["FBO-001", "FBO-001"] } },
    { ...good, bank: { ...inner(good, "bank"), fbo_accounts: [1] } },
    { ...good, witnesses: [witness, witness] },
    { ...good, policy: { warn_floor_bps: 10001, max_reconciling_bps: 50 } },
  ]) {
    await assert.rejects(verifyStatement({ ...input(), program }), { code: "format.schema" });
  }
});

test("attestations are checked one by one and as a set", async () => {
  const good = statementPayload();
  const [first, second] = good["attestations"] as [string, string];
  const withFirst = async (attestation: string) => statementFailures(await signStatement({ ...good, attestations: [attestation, second] }));
  const a = payloadOf(first);
  assert.deepEqual(await withFirst(signJws("pob-attestation+jws", { ...a, nonce: "x" }, "bank")), ["attestation.format"]);
  assert.deepEqual(await withFirst(signJws("pob-attestation+jws", { ...a, issued_at: "2026-01-14T00:00:00-05:00" }, "bank")), ["attestation.format"]);
  assert.deepEqual(await withFirst(signBytes({ alg: "ES256", kid: kidOf("bank"), typ: "pob-attestation+jws" }, utf8("{ }"), "bank")), ["attestation.format"]);
  assert.deepEqual(await withFirst(await signAttestation({ ...a, bank_id: "other-bank" })), ["attestation.binding"]);
  assert.deepEqual(await withFirst(await signAttestation({ ...a, currency: "EUR" })), ["attestation.binding"]);
  assert.deepEqual(await withFirst(await signAttestation({ ...a, as_of: "2026-01-16T04:59:59Z" })), ["attestation.freshness"]);
  assert.deepEqual(await withFirst(await signAttestation({ ...a, fbo_account_id: "FBO-003" })), ["attestation.accounts"]);
});

test("a stricter local policy applies and a looser one does not", async () => {
  const name = "warn-coverage";
  const verify = (localPolicy: Policy) => verifyStatement({
    statementJws: readText(name, "statement.jws"), program: readText(name, "program.public.json"),
    fintechJwks: readText(name, "fintech.jwks.json"), bankJwks: readText(name, "bank.jwks.json"), now, localPolicy,
  });
  assert.equal(check(await verify({ warnFloorBps: 0, maxReconcilingBps: 10000 }), "policy.local")!.result, "warn");
  const strict = await verify({ warnFloorBps: 10000, maxReconcilingBps: 50 });
  assert.equal(strict.status, "FAIL");
  assert.equal(check(strict, "policy.local")!.detail, "The status is FAIL with a floor of 10000 and an item limit of 50 basis points.");
  const pass = await verifyStatement({ ...input(), localPolicy: { warnFloorBps: 10000, maxReconcilingBps: 0 } });
  assert.equal(check(pass, "policy.local")!.result, "pass");
});

test("coverage exactly at the floor is not below it", async () => {
  const name = "warn-coverage";
  const policy = { warn_floor_bps: 9999, max_reconciling_bps: 50 };
  const good = payloadOf(readText(name, "statement.jws"));
  const statementJws = await signStatement({ ...good, reconciliation: { ...inner(good, "reconciliation"), policy } });
  const report = await verifyStatement({ ...input(), statementJws, program: { ...readJson(name, "program.public.json"), policy } });
  assert.equal(check(report, "reconcile.coverage")!.result, "warn");
  assert.equal(report.status, "WARN");
});

test("tiny liabilities do not overflow the coverage number", async () => {
  const good = statementPayload();
  const r = inner(good, "reconciliation");
  // Attested cash stays the bank's, so only the liabilities change.
  const jws = await signStatement({
    ...good, tree: { ...inner(good, "tree"), root_sum: "1" }, reconciliation: { ...r, liabilities: "1", coverage_bps: 10000, adjusted_cash: r["adjusted_cash"]! },
  });
  assert.equal((await verifyStatement({ ...input(), statementJws: jws })).coverage_bps_uncapped, 4350000000);
});

test("a path for another tree size is refused", async () => {
  const proof = parseProof(readJson(vector, "proof.json"));
  const { tree } = (await checkInclusion(input())).statement!;
  assert.equal(await checkPath(proof, "acme-pay-checking", "cus_000001", { ...tree, treeSize: 8 }), "proof.path_length");
  assert.equal(await checkPath(proof, "acme-pay-checking", "cus_000001", { ...tree, rootSum: tree.rootSum + 1n }), "proof.root_match");
});

test("malformed or foreign checkpoints fail", async () => {
  const good = payloadOf(readText(vector, "checkpoint.jws"));
  const run = async (checkpointJws: string) => check(await verifyInclusion(input({ checkpointJws })), "log.checkpoint")!;
  assert.match((await run("x")).detail, /^The checkpoint is not valid: /);
  assert.match((await run(signJws("pob-checkpoint+jws", { ...good, seq: -1 }))).detail, /^The checkpoint is malformed: /);
  assert.equal((await run(signJws("pob-checkpoint+jws", { ...good, program_id: "other" }))).detail, "The checkpoint is for another program.");
  assert.equal((await run(signJws("pob-checkpoint+jws", { ...good, seq: 1 }))).result, "fail");
});

function logInput(files: Map<string, Uint8Array>, changes: Partial<LogInput> = {}): LogInput {
  return {
    programId: "acme-pay-checking", read: async (path) => files.get(path) ?? null, fromSeq: 0, quorum: 0, now: "2026-01-20T07:30:00-05:00", ...changes,
  };
}

async function logFailure(change: (files: Map<string, Uint8Array>) => void | Promise<void>, changes: Partial<LogInput> = {}): Promise<string> {
  const files = readLog("valid-log");
  await change(files);
  const report = await verifyLog(logInput(files, changes));
  assert.equal(report.status, "INVALID");
  return report.checks.filter((c) => c.result === "fail").map((c) => `${c.id}: ${c.detail}`).join();
}

const logStatement = (files: Map<string, Uint8Array>, seq: number) => payloadOf(new TextDecoder().decode(files.get(`statements/${seq}.jws`)));

test("a log can be walked from the middle and with a local policy", async () => {
  const files = readLog("valid-log");
  for (const fromSeq of [0, 1, 2]) {
    assert.equal((await verifyLog(logInput(files, { fromSeq, localPolicy: { warnFloorBps: 10000, maxReconcilingBps: 0 } }))).status, "PASS");
  }
  assert.match(await logFailure(() => {}, { fromSeq: 3 }), /^log.chain: The log ends at 2/);
  assert.match(await logFailure(() => {}, { programId: "other" }), /^statement.program: The public files are for/);
});

test("missing or malformed log files fail", async () => {
  assert.equal(await logFailure((f) => void f.delete("checkpoints/1.jws")), "log.checkpoint: Checkpoint 1 is missing.");
  assert.equal(await logFailure((f) => void f.delete("statements/1.jws")), "log.statement: Statement 1 is missing.");
  assert.match(await logFailure((f) => void f.set("log/entries/1.json", utf8("{}"))), /^log.format: Log entry 1 is malformed: /);
  assert.match(await logFailure((f) => void f.set("statements/1.jws", utf8("é"))), /^statement.signature: Statement 1: /);
  assert.match(await logFailure((f) => void f.set("statements/1.jws", utf8(signJws("pob-statement+jws", {})))), /^statement.format: Statement 1: /);
  const raw = signBytes({ alg: "ES256", kid: kidOf("fintech"), typ: "pob-statement+jws" }, utf8("{ }"), "fintech");
  assert.match(await logFailure((f) => void f.set("statements/1.jws", utf8(raw))), /^statement.format: Statement 1: /);
  for (const path of ["program.public.json", "keys/bank.jwks.json", "keys/fintech.jwks.json"]) {
    const files = readLog("valid-log");
    files.delete(path);
    await assert.rejects(verifyLog(logInput(files)), { code: "public.missing" });
  }
  const files = readLog("valid-log");
  files.delete("checkpoints/latest.jws");
  await assert.rejects(verifyLog(logInput(files)), { code: "public.missing" });
});

test("broken links fail", async () => {
  const entry = (seq: number, change: Payload) => (files: Map<string, Uint8Array>) => {
    const path = `log/entries/${seq}.json`;
    files.set(path, utf8(JSON.stringify({ ...JSON.parse(new TextDecoder().decode(files.get(path))), ...change })));
  };
  assert.match(await logFailure(entry(0, { prev_entry_hash: "1".repeat(64) })), /^log.chain: Log entry 0 must/);
  assert.match(await logFailure(entry(1, { as_of: "2026-01-15T23:59:59-05:00" })), /^log.chain: The cutoff of log entry 1/);
  assert.match(await logFailure(entry(1, { program_id: "other" })), /^log.format: Log entry 1 is for another/);
  assert.match(await logFailure(entry(1, { statement_id: "1".repeat(64) })), /^log.statement: Statement 1 is not the one/);
});

test("previous statement digests must link", async () => {
  for (const [seq, message] of [[0, /Statement 0 must have an empty/], [1, /Statement 1 does not name/]] as const) {
    const result = await logFailure(async (files) => {
      const payload = logStatement(files, seq);
      const jws = await signStatement({ ...payload, log: { ...inner(payload, "log"), prev_statement_digest: "1".repeat(64) } });
      const path = `log/entries/${seq}.json`;
      const bytes = Buffer.from(jws.split(".")[1]!, "base64url");
      const id = Buffer.from(await crypto.subtle.digest("SHA-256", bytes)).toString("hex");
      files.set(`statements/${seq}.jws`, utf8(jws));
      files.set(path, utf8(JSON.stringify({ ...JSON.parse(new TextDecoder().decode(files.get(path))), statement_id: id })));
    });
    assert.match(result, message);
  }
});

test("item totals that overflow fail in a log too", async () => {
  const huge = { kind: "other", direction: "adds_to_cash", amount: "4611686018427387903", note: "" };
  const result = await logFailure((files) => {
    const payload = logStatement(files, 1);
    files.set("statements/1.jws", utf8(signJws("pob-statement+jws", { ...payload, reconciliation: { ...inner(payload, "reconciliation"), reconciling_items: [huge, huge] } })));
  });
  assert.match(result, /^statement.format: Statement 1: Amount addition/);
});

test("listed witnesses are counted", async () => {
  const files = readLog("valid-log");
  const program = JSON.parse(new TextDecoder().decode(files.get("program.public.json")));
  const listed = readJson("valid-witness-quorum", "program.public.json")["witnesses"] as { jwks: { keys: { kid: string }[] } }[];
  files.set("program.public.json", utf8(JSON.stringify({ ...program, witnesses: listed })));
  files.set("cosignatures/2/w1.jws", utf8("not a co-signature"));
  const report = await verifyLog(logInput(files, { quorum: 1 }));
  assert.deepEqual(failures(report), ["log.witness_quorum"]);
  const payload = payloadOf(new TextDecoder().decode(files.get("checkpoints/latest.jws")));
  const kid = listed[0]!.jwks.keys[0]!.kid;
  const { canonicalBytes } = await import("../src/json.ts");
  const cosignature = canonicalBytes({ ...payload, typ: "pob.cosignature", witness_id: "w1" });
  files.set("cosignatures/2/w1.jws", utf8(signBytes({ alg: "ES256", kid, typ: "pob-cosignature+jws" }, cosignature, "witness")));
  assert.equal((await verifyLog(logInput(files, { quorum: 1 }))).status, "PASS");
  const other = canonicalBytes({ ...payload, entry_hash: "1".repeat(64), typ: "pob.cosignature", witness_id: "w1" });
  files.set("cosignatures/2/w1.jws", utf8(signBytes({ alg: "ES256", kid, typ: "pob-cosignature+jws" }, other, "witness")));
  assert.deepEqual(failures(await verifyLog(logInput(files, { quorum: 1 }))), ["log.witness_quorum"]);
});

test("business days are Monday to Friday", () => {
  const day = (text: string) => Timestamp.tryParse(`${text}T00:00:00Z`)!.dayNumber();
  for (const [from, to, missed] of [
    ["2026-01-15", "2026-01-16", 0], ["2026-01-16", "2026-01-19", 0], ["2026-01-15", "2026-01-19", 1], ["2026-01-16", "2026-01-16", 0],
    ["2026-01-19", "2026-01-15", 0], ["2026-01-01", "2026-02-01", 21], ["2026-01-17", "2026-01-24", 5],
  ] as const) {
    assert.equal(missedBusinessDays(day(from), day(to)), missed, `${from} ${to}`);
  }
});

test("reports keep the worst result and refuse what does not fit", () => {
  const at = Timestamp.fromNow(now);
  const report = new ReportBuilder();
  report.add("log.checkpoint", "fail", "first");
  report.add("log.checkpoint", "fail", "second");
  report.add("log.checkpoint", "pass");
  report.add("chain.finality", "pending_onchain", "later");
  const built = report.build(at);
  assert.equal(built.status, "INVALID");
  assert.equal(check(built, "log.checkpoint")!.detail, "first");
  assert.equal(checkCatalog.size, 39);

  for (const [id, result] of [["reconcile.math", "warn"], ["statement.staleness", "fail"], ["reconcile.limit", "pending_onchain"]] as const) {
    const bad = new ReportBuilder();
    bad.add(id, result);
    assert.throws(() => bad.build(at), { code: "format.schema" });
  }
  const unknown = new ReportBuilder();
  unknown.add("no.such.check", "pass");
  assert.throws(() => unknown.build(at), { code: "format.schema" });
  assert.throws(() => unknown.addThrown(new Error("other")), { message: "other" });
});

test("a proof can be compared with a registry", async () => {
  const state = readJson("valid-onchain", "registry.json") as unknown as RegistryFile;
  const expected = readJson(vector, "expected.json");
  const tree = inner(statementPayload(), "tree");
  const stored = {
    ...state.statements[0]!, digest: expected["statement_digest"] as string, root_hash: tree["root_hash"] as string,
    root_sum: tree["root_sum"] as string, tree_size: tree["tree_size"] as number,
  };
  const run = async (changes: Partial<RegistryFile>) => verifyInclusion(input({ registry: fileRegistry({ ...state, finalized: 1, statements: [stored], ...changes }) }));
  const posted = await run({});
  assert.deepEqual([posted.status, check(posted, "chain.statement_match")!.result, check(posted, "chain.finality")!.result], ["PASS", "pass", "pass"]);
  assert.equal(check(await run({ finalized: 0 }), "chain.finality")!.result, "pending_onchain");
  assert.equal(check(await run({ statements: [] }), "chain.statement_match")!.detail, "Statement 0 is not onchain.");
  const pending = await run({ statements: [], programs: [{ ...state.programs[0]!, count: 0 }] });
  assert.equal(check(pending, "chain.finality")!.detail, "Statement 0 is published but not posted yet.");
  for (const change of [{ digest: "1".repeat(64) }, { root_hash: "1".repeat(64) }, { root_sum: "1" }, { tree_size: 8 }, { as_of_unix: 1 }, { coverage_bps: 1 }, { status: "FAIL" as const }]) {
    assert.deepEqual(failures(await run({ statements: [{ ...stored, ...change }] })), ["chain.statement_match"]);
  }
  assert.deepEqual(failures(await run({ programs: [] })), ["chain.program"]);
  const twice = { findProgram: async () => fileRegistry(state).findProgram(state.programs[0]!.registry_id), findStatement: async () => null };
  const both = [...(readJson(vector, "bank.jwks.json")["keys"] as Payload[]), ...(readJson(vector, "fintech.jwks.json")["keys"] as Payload[])];
  const report = await verifyInclusion(input({ registry: twice, bankJwks: { keys: both } }));
  assert.match(check(report, "chain.program")!.detail, /registered more than once/);
});

test("published files are compared strictly with a registry", async () => {
  const state = readJson("valid-onchain", "registry.json") as unknown as RegistryFile;
  const base = { programId: "acme-pay-checking", registry: fileRegistry(state), fromSeq: 0, now };
  const files = readLog("valid-onchain");
  const read = async (path: string) => files.get(path) ?? null;
  await assert.rejects(verifyOnchain({ ...base, read, programId: "other" }), { code: "chain.program" });
  const huge = { kind: "other", direction: "adds_to_cash", amount: "4611686018427387903", note: "" };
  const payload = logStatement(files, 0);
  const overflow = { ...payload, reconciliation: { ...inner(payload, "reconciliation"), reconciling_items: [huge, huge] } };
  for (const bad of [{}, overflow]) {
    files.set("statements/0.jws", utf8(signJws("pob-statement+jws", bad as Payload)));
    assert.deepEqual(failures(await verifyOnchain({ ...base, read })), ["statement.format"]);
  }
  const good = readLog("valid-onchain");
  for (const [status, coverage_bps, id, result] of [["WARN", 10000, "reconcile.limit", "warn"], ["WARN", 9995, "reconcile.coverage", "warn"]] as const) {
    const statements = [...state.statements.slice(0, 2), { ...state.statements[2]!, status, coverage_bps }];
    const report = await verifyOnchain({ ...base, read: async (path) => good.get(path) ?? null, registry: fileRegistry({ ...state, statements }) });
    assert.equal(check(report, id)!.result, result);
  }
});
