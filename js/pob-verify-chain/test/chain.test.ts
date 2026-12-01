/** Reads a local Anvil chain. The reports must be those of the shared onchain vectors, and of the .NET verifier. */
import assert from "node:assert/strict";
import { createServer, type Server } from "node:http";
import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { after, before, test } from "node:test";
import { canonicalText, checkInclusion, parseProof, PobError, reportJson, verifyInclusion, verifyOnchain } from "pob-verify";
import { type Abi, encodeAbiParameters, type Hex } from "viem";
import { ChainRegistry, directoryAbi, registryAbi } from "../src/index.ts";
import { Anvil, artifact, vectors } from "./anvil.ts";

const programId = "acme-pay-checking";
const accounts = ["FBO-001", "FBO-002"];
const onchain = join(vectors, "cases/valid-onchain");
const text = (folder: string, path: string) => readFileSync(join(folder, path), "utf8");
const read = async (path: string) => {
  const full = join(onchain, "public", path);
  return existsSync(full) ? new Uint8Array(readFileSync(full)) : null;
};

let anvil: Anvil;

before(async () => {
  anvil = await Anvil.start();
});

after(async () => {
  await anvil.stop();
});

const open = () => ChainRegistry.open({ rpcUrl: anvil.rpcUrl, registry: anvil.registry });

async function expectVector(registry: ChainRegistry, name: string): Promise<void> {
  const report = await verifyOnchain({ programId, read, registry, fromSeq: 0, now: "2026-01-20T07:30:00-05:00" });
  const expected = canonicalText(JSON.parse(text(join(vectors, "cases", name), "expected-report.json")));
  assert.equal(reportJson({ ...report, verifier: "pob-test-vectors" }), expected, name);
}

function customer(registry: ChainRegistry, folder: string) {
  return {
    statementJws: text(folder, "statement.jws"),
    program: text(folder, "program.public.json"),
    fintechJwks: text(folder, "fintech.jwks.json"),
    bankJwks: text(folder, "bank.jwks.json"),
    proof: text(folder, "proof.json"),
    customerRef: "cus_000001",
    checkpointJws: text(folder, "checkpoint.jws"),
    cosignatures: [],
    witnessJwks: {},
    quorum: 0,
    now: "2026-01-16T07:30:00-05:00",
    registry,
  };
}

test("the interfaces equal the Foundry build", () => {
  // Names of outputs and internal types do not change the encoding.
  const bare = (value: unknown): unknown =>
    Array.isArray(value)
      ? value.map(bare)
      : typeof value === "object" && value !== null
        ? Object.fromEntries(Object.entries(value).filter(([key]) => key !== "internalType").map(([key, member]) => [key, bare(member)]))
        : value;
  const compare = (own: Abi, name: "BankDirectory" | "PobRegistry") => {
    const built = artifact(name).abi.map(bare);
    for (const item of own) {
      const match = built.find((b) => (b as { type: string; name?: string }).type === item.type && "name" in item && (b as { name?: string }).name === item.name);
      assert.deepEqual(bare(item), match);
    }
  };
  compare(registryAbi as Abi, "PobRegistry");
  compare(directoryAbi as Abi, "BankDirectory");
});

test("a posted log gives the reports of the shared vectors", async () => {
  await anvil.deploy();
  const registryId = await anvil.register(programId, accounts);
  const registry = await open();
  await expectVector(registry, "valid-onchain-empty");
  for (const seq of [0, 1, 2]) {
    await anvil.post(registryId, text(onchain, `public/statements/${seq}.jws`));
    if (seq === 1) {
      await anvil.mine(100);
      await expectVector(registry, "warn-onchain-not-posted");
    }
  }
  await expectVector(registry, "valid-onchain-not-final");
  await anvil.mine(100);
  await expectVector(registry, "valid-onchain");

  const events = await registry.events(registryId, 0n, await anvil.client.getBlockNumber());
  assert.deepEqual(events.map((e) => [e.seq, e.status, e.coverageBps]), [[0, "PASS", 10000], [1, "PASS", 10000], [2, "PASS", 10000]]);
  for (const event of events) {
    const stored = (await registry.findStatement(registryId, event.seq, false))!;
    assert.deepEqual([event.rootHash, event.rootSum, event.asOfUnix], [stored.rootHash, stored.rootSum, stored.asOfUnix]);
    assert.ok(stored.postedAtUnix >= 1795700000 && event.blockNumber > 0n);
  }
  assert.deepEqual(await registry.events("1".repeat(64), 0n, await anvil.client.getBlockNumber()), []);
});

test("a customer proof is checked against the onchain root", async () => {
  const folder = join(vectors, "cases/valid-three-customers");
  await anvil.deploy();
  const registryId = await anvil.register(programId, accounts);
  const registry = await open();
  const check = async (id: string) => (await verifyInclusion(customer(registry, folder))).checks.find((c) => c.id === id);
  assert.equal((await check("chain.finality"))?.detail, "Statement 0 is published but not posted yet.");
  assert.equal(await check("chain.statement_match"), undefined);

  await anvil.post(registryId, text(folder, "statement.jws"));
  const { report, proof } = await checkInclusion(customer(registry, folder));
  assert.equal(report.status, "PASS");
  assert.equal((await check("chain.statement_match"))?.result, "pass");
  assert.equal((await check("chain.finality"))?.result, "pending_onchain");
  assert.equal(await registry.verifyInclusion(registryId, 0, proof!), true);
  assert.equal(await registry.verifyInclusion(registryId, 1, proof!), false);
  const tampered = parseProof(text(join(vectors, "cases/invalid-sibling-sum"), "proof.json"));
  assert.equal(await registry.verifyInclusion(registryId, 0, tampered), false);
  await anvil.mine(100);
  assert.equal((await check("chain.finality"))?.result, "pass");

  // Another sound statement of the same program and day, shown to one customer only.
  const other = await verifyInclusion(customer(registry, join(vectors, "cases/valid-padded-tree")));
  assert.deepEqual(other.checks.filter((c) => c.result === "fail").map((c) => c.id), ["chain.statement_match"]);
  assert.equal(other.status, "INVALID");
});

test("a registry that hides an accepted statement is reported", async () => {
  const folder = join(vectors, "cases/valid-three-customers");
  const registry = await open();
  const hiding = {
    findProgram: async (id: string) => {
      const program = await registry.findProgram(id);
      return program && { ...program, count: 1 };
    },
    findStatement: async () => null,
  };
  const report = await verifyInclusion({ ...customer(registry, folder), registry: hiding });
  assert.deepEqual(report.checks.filter((c) => c.result === "fail").map((c) => c.detail), ["Statement 0 is not onchain."]);
});

test("programs that are missing or registered twice are invalid", async () => {
  const folder = join(vectors, "cases/valid-three-customers");
  await anvil.deploy();
  const registry = await open();
  const failure = async (changes: object) =>
    (await verifyInclusion({ ...customer(registry, folder), ...changes })).checks.filter((c) => c.result === "fail").map((c) => c.detail);
  assert.deepEqual(await failure({}), [`Program ${programId} is not registered with the published keys.`]);

  await anvil.register(programId, accounts);
  const program = { findStatement: async () => null, findProgram: async () => registryProgram };
  const registryProgram = await registry.findProgram(await registryIdFromVector());
  const keys = JSON.parse(text(folder, "bank.jwks.json")).keys.concat(JSON.parse(text(folder, "fintech.jwks.json")).keys);
  assert.deepEqual(await failure({ registry: program, bankJwks: { keys } }), [`Program ${programId} is registered more than once with the published keys.`]);
  await assert.rejects(verifyOnchain({ programId: "other", read, registry, fromSeq: 0, now: new Date(0) }), { code: "chain.program" });
});

async function registryIdFromVector(): Promise<string> {
  return JSON.parse(text(onchain, "registry.json")).programs[0].registry_id;
}

test("published statements that cannot be read are reported", async () => {
  const state = JSON.parse(text(onchain, "registry.json"));
  const p = state.programs[0];
  const statement = { ...state.statements[0] };
  const registry = {
    findProgram: async () => ({
      registryId: p.registry_id, programKey: p.program_key, fintechKeyThumbprint: p.fintech_kid, bankId: p.bank_id, bankKeyThumbprint: p.bank_kid,
      policy: { warnFloorBps: 9990, maxReconcilingBps: 50 }, fboKeys: p.fbo_keys, count: 1,
    }),
    findStatement: async () => ({
      seq: 0, digest: statement.digest, rootHash: statement.root_hash, rootSum: BigInt(statement.root_sum), treeSize: statement.tree_size,
      asOfUnix: statement.as_of_unix, postedAtUnix: statement.posted_at_unix, coverageBps: 10000, status: "WARN" as const,
    }),
  };
  const bad = text(join(vectors, "cases/invalid-unknown-field"), "statement.jws");
  const report = await verifyOnchain({
    programId, registry, fromSeq: 0, now: "2026-01-16T07:30:00-05:00",
    read: async (path) => (path === "statements/0.jws" ? new TextEncoder().encode(bad) : read(path)),
  });
  assert.deepEqual(report.checks.filter((c) => c.result === "fail").map((c) => c.id), ["statement.format"]);
  // A registry status of WARN with full coverage comes from the item limit.
  const warned = await verifyOnchain({ programId, read, registry, fromSeq: 0, now: "2026-01-16T07:30:00-05:00" });
  assert.equal(warned.checks.find((c) => c.id === "reconcile.limit")?.result, "warn");
});

test("bad locations are refused", async () => {
  await assert.rejects(ChainRegistry.open({ rpcUrl: "ftp://x", registry: anvil.registry }), { code: "chain.rpc" });
  await assert.rejects(ChainRegistry.open({ rpcUrl: anvil.rpcUrl, registry: "0x1" }), { code: "format.address" });
  await assert.rejects(ChainRegistry.open({ rpcUrl: anvil.rpcUrl, registry: `0x${"1".repeat(40)}` }), { code: "chain.rpc" });
  await assert.rejects(ChainRegistry.open({ rpcUrl: anvil.rpcUrl, registry: anvil.directory }), { code: "chain.refused" });
  await assert.rejects(ChainRegistry.open({ rpcUrl: "http://127.0.0.1:1", registry: anvil.registry }), (error) => error instanceof PobError && error.code === "chain.rpc");
});

/** An endpoint that answers every call with the same bytes. */
async function answering(answers: readonly Hex[], run: (rpcUrl: string) => Promise<void>): Promise<void> {
  let next = 0;
  const server: Server = createServer((request, response) => {
    let body = "";
    request.on("data", (chunk: Buffer) => (body += chunk.toString("utf8")));
    request.on("end", () => {
      const { id } = JSON.parse(body) as { id: number };
      response.setHeader("content-type", "application/json");
      response.end(JSON.stringify({ jsonrpc: "2.0", id, result: answers[Math.min(next++, answers.length - 1)] }));
    });
  });
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const address = server.address();
  try {
    await run(`http://127.0.0.1:${typeof address === "object" ? address!.port : 0}`);
  } finally {
    server.closeAllConnections();
    await new Promise((resolve) => server.close(resolve));
  }
}

test("a registry with nonsense answers is refused", async () => {
  const address = encodeAbiParameters([{ type: "address" }], [anvil.directory]);
  const zero = `0x${"0".repeat(64)}` as const;
  const posted = encodeAbiParameters(
    [{ type: "bytes32" }, { type: "bytes32" }, { type: "uint64" }, { type: "uint64" }, { type: "uint64" }, { type: "uint32" }, { type: "uint16" }, { type: "uint8" }],
    [zero, zero, 0n, 0n, 0n, 1, 0, 9],
  );
  await answering([address, posted], async (rpcUrl) => {
    const registry = await ChainRegistry.open({ rpcUrl, registry: anvil.registry });
    await assert.rejects(registry.findStatement("0".repeat(64), 0, false), { code: "chain.rpc" });
  });
  // A program whose bank directory has no code.
  const program = encodeAbiParameters(
    registryAbi[1].outputs,
    [{
      registration: { programKey: zero, fintechKey: { x: zero, y: zero }, bankId: zero, policy: { warnFloorBps: 0, maxReconcilingBps: 0 }, fboKeys: [] },
      poster: anvil.directory, count: 0n, lastDigest: zero, lastAsOf: 0n,
    }],
  );
  await answering([address, program, "0x"], async (rpcUrl) => {
    const registry = await ChainRegistry.open({ rpcUrl, registry: anvil.registry });
    await assert.rejects(registry.findProgram("0".repeat(64)), { code: "chain.rpc" });
  });
});
