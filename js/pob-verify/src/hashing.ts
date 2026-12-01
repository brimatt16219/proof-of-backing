/** Domain-separated hashes: tree, compact messages (spec sections 3 and 6). */
import { addAmounts, type Bytes, concat, equalBytes, lengthPrefixed, maxAmount, u64, utf8 } from "./core.ts";
import {
  type BankAttestation, type CompactSignature, type InclusionProof, previousDigest, type Reconciliation, type Statement, type TreeCommitment,
} from "./formats.ts";
import { sha256, type VerifyKey } from "./keys.ts";

/** Half of the P-256 group order. Contracts accept only an s up to it. */
const halfOrder = 0xffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551n / 2n;
const order = 0xffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551n;

function tagged(tag: string, ...parts: readonly Uint8Array[]): Bytes {
  return concat(utf8(tag), new Uint8Array(1), ...parts);
}

/** The account commitment of a customer. */
export async function accountHash(programId: string, customerRef: string): Promise<Bytes> {
  return sha256(tagged("pob/0.1/acct", lengthPrefixed(programId), lengthPrefixed(customerRef)));
}

/** The hash of a customer leaf. */
export async function leafHash(salt: Bytes, account: Bytes, balance: bigint): Promise<Bytes> {
  return sha256(tagged("pob/0.1/leaf", salt, account, u64(balance)));
}

/** The hash of an inner node, which covers both child hashes and both child sums. */
export async function nodeHash(leftHash: Bytes, leftSum: bigint, rightHash: Bytes, rightSum: bigint): Promise<Bytes> {
  return sha256(tagged("pob/0.1/node", leftHash, u64(leftSum), rightHash, u64(rightSum)));
}

/** The onchain key of a program or an FBO account. */
export async function compactKey(id: string): Promise<Bytes> {
  return sha256(lengthPrefixed(id));
}

/** A failed step of a path check. */
export type PathFailure = "proof.account" | "proof.path_length" | "proof.leaf_index" | "proof.overflow" | "proof.root_match";

/** Checks that a balance is inside a commitment (spec section 3). Returns null when valid. */
export async function checkPath(proof: InclusionProof, programId: string, customerRef: string, tree: TreeCommitment): Promise<PathFailure | null> {
  if (!equalBytes(proof.account, await accountHash(programId, customerRef))) {
    return "proof.account";
  }
  if (2 ** proof.path.length !== tree.treeSize) {
    return "proof.path_length";
  }
  if (proof.leafIndex >= tree.treeSize) {
    return "proof.leaf_index";
  }
  let hash = await leafHash(proof.salt, proof.account, proof.balance);
  let sum = proof.balance;
  let index = proof.leafIndex;
  for (const step of proof.path) {
    if (sum + step.sum > maxAmount) {
      return "proof.overflow";
    }
    hash = index % 2 === 0 ? await nodeHash(hash, sum, step.hash, step.sum) : await nodeHash(step.hash, step.sum, hash, sum);
    sum += step.sum;
    index = Math.floor(index / 2);
  }
  return equalBytes(hash, tree.rootHash) && sum === tree.rootSum ? null : "proof.root_match";
}

/** The sum of items in one direction. */
export function itemTotal(section: Reconciliation, direction: "adds_to_cash" | "subtracts_from_cash"): bigint {
  return section.items.filter((item) => item.direction === direction).reduce((sum, item) => addAmounts(sum, item.amount), 0n);
}

/** The bytes covered by a statement's compact signature. */
export async function statementPreimage(statement: Statement): Promise<Bytes> {
  const section = statement.reconciliation;
  const status = { PASS: 1, WARN: 2, FAIL: 3 }[section.status];
  return tagged(
    "pob/0.1/stmt",
    await compactKey(statement.programId),
    u64(BigInt(statement.log.seq)),
    u64(BigInt(statement.asOf.unixSeconds)),
    statement.tree.rootHash,
    u64(statement.tree.rootSum),
    u64(BigInt(statement.tree.treeSize)),
    u64(section.attestedCash),
    u64(itemTotal(section, "adds_to_cash")),
    u64(itemTotal(section, "subtracts_from_cash")),
    u64(section.receivables),
    Uint8Array.of(status),
    previousDigest(statement),
  );
}

/** The bytes covered by an attestation's compact signature. */
export async function attestationPreimage(attestation: BankAttestation): Promise<Bytes> {
  return tagged(
    "pob/0.1/attest",
    await compactKey(attestation.programId),
    await compactKey(attestation.fboAccountId),
    u64(BigInt(attestation.asOf.unixSeconds)),
    u64(attestation.ledgerBalance),
    await sha256(utf8(attestation.nonce)),
  );
}

/** Checks the digest against the preimage, then the signature. Returns null when valid. */
export async function checkCompact(compact: CompactSignature, preimage: Bytes, key: VerifyKey): Promise<"compact.digest" | "compact.signature" | null> {
  if (!equalBytes(compact.digest, await sha256(preimage))) {
    return "compact.digest";
  }
  const r = toInteger(compact.r);
  const s = toInteger(compact.s);
  if (r === 0n || r >= order || s === 0n || s > halfOrder) {
    return "compact.signature";
  }
  // WebCrypto hashes the preimage itself, and that hash is the digest.
  return (await key.verify(concat(compact.r, compact.s), preimage)) ? null : "compact.signature";
}

function toInteger(bytes: Uint8Array): bigint {
  return bytes.reduce((value, byte) => (value << 8n) | BigInt(byte), 0n);
}
