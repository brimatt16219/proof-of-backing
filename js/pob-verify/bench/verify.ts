/** Times the full customer check for a tree of 1,048,576 leaves (spec section 11). Exits with 1 when the target is missed. */
import { readFileSync } from "node:fs";
import { availableParallelism, cpus } from "node:os";
import { join } from "node:path";
import { accountHash, type InclusionProof, leafHash, verifyInclusion } from "../src/index.ts";
import { checkPath, nodeHash } from "../src/hashing.ts";
import { Timestamp } from "../src/timestamp.ts";

const runs = 1000;
const targetMs = 1000;
const depth = 20;
const programId = "acme-pay-checking";
const folder = join(import.meta.dirname, "../../../spec/test-vectors/cases/valid-three-customers");
const read = (path: string) => readFileSync(join(folder, path), "utf8");

// The statement part costs the same for every tree size, so the vector's statement is used.
const input = {
  statementJws: read("statement.jws"),
  program: read("program.public.json"),
  fintechJwks: read("fintech.jwks.json"),
  bankJwks: read("bank.jwks.json"),
  proof: read("proof.json"),
  customerRef: "cus_000001",
  checkpointJws: read("checkpoint.jws"),
  cosignatures: [],
  witnessJwks: {},
  quorum: 0,
  now: "2026-01-16T07:30:00-05:00",
};

// A path of 20 steps needs no tree: any siblings give some root.
const account = await accountHash(programId, "cus_000001");
const salt = new Uint8Array(32);
const path = Array.from({ length: depth }, (_, i) => ({ hash: new Uint8Array(32).fill(i), sum: BigInt(i) }));
let hash = await leafHash(salt, account, 125000n);
let sum = 125000n;
for (const step of path) {
  hash = await nodeHash(hash, sum, step.hash, step.sum);
  sum += step.sum;
}
const proof: InclusionProof = {
  programId, asOf: Timestamp.tryParse("2026-01-15T23:59:59-05:00")!, statementId: "0".repeat(64), account, salt, balance: 125000n, leafIndex: 0, path,
};
const tree = { rootHash: hash, rootSum: sum, treeSize: 2 ** depth };

let total = 0;
let slowest = 0;
let failures = 0;
for (let i = 0; i < runs; i++) {
  const start = performance.now();
  const report = await verifyInclusion(input);
  const code = await checkPath(proof, programId, "cus_000001", tree);
  const elapsed = performance.now() - start;
  failures += report.status === "PASS" && code === null ? 0 : 1;
  total += elapsed;
  slowest = Math.max(slowest, elapsed);
}
console.log(`Machine: ${cpus()[0]?.model}, ${availableParallelism()} logical processors, Node ${process.version}`);
console.log(`Verify statement and proof: ${(total / runs).toFixed(2)} ms average, ${slowest.toFixed(1)} ms slowest of ${runs} (target below ${targetMs / 1000} s)`);
console.log(`Failures: ${failures}`);
process.exitCode = failures === 0 && slowest < targetMs ? 0 : 1;
