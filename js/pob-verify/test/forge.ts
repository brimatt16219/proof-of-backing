/** Signs test data with the fixed test keys, as a dishonest fintech or bank would. */
import { createPrivateKey, sign as signRaw } from "node:crypto";
import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { toBase64Url, toHex, utf8 } from "../src/core.ts";
import { parseAttestation, parseStatement } from "../src/formats.ts";
import { attestationPreimage, statementPreimage } from "../src/hashing.ts";
import { canonicalBytes, type Plain } from "../src/json.ts";
import { sha256 } from "../src/keys.ts";

const vectors = join(import.meta.dirname, "../../../spec/test-vectors");
const order = 0xffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551n;

export type Signer = "fintech" | "bank" | "witness" | "stranger";
export type Payload = { [name: string]: Plain };

export function readText(name: string, path: string): string {
  return readFileSync(join(vectors, "cases", name, path), "utf8");
}

export function readJson(name: string, path: string): Payload {
  return JSON.parse(readText(name, path));
}

/** The public folder of a log case, as a map that tests can change. */
export function readLog(name: string): Map<string, Uint8Array> {
  const files = new Map<string, Uint8Array>();
  const paths = ["program.public.json", "keys/fintech.jwks.json", "keys/bank.jwks.json", "checkpoints/latest.jws"];
  for (const seq of [0, 1, 2]) {
    paths.push(`log/entries/${seq}.json`, `statements/${seq}.jws`, `checkpoints/${seq}.jws`);
  }
  for (const path of paths) {
    const full = join(vectors, "cases", name, "public", path);
    if (existsSync(full)) {
      files.set(path, new Uint8Array(readFileSync(full)));
    }
  }
  return files;
}

/** Takes a member that is an object. */
export function inner(value: Payload, name: string): Payload {
  return value[name] as Payload;
}

export function payloadOf(jws: string): Payload {
  return JSON.parse(Buffer.from(jws.split(".")[1]!, "base64url").toString("utf8"));
}

function sign(signer: Signer, data: Uint8Array): Uint8Array {
  const key = createPrivateKey(readFileSync(join(vectors, "keys", `${signer}.private.pem`)));
  return new Uint8Array(signRaw("sha256", data, { key, dsaEncoding: "ieee-p1363" }));
}

/** Signs any bytes with any header. */
export function signBytes(header: Plain, payload: Uint8Array, signer: Signer): string {
  const input = `${toBase64Url(canonicalBytes(header))}.${toBase64Url(payload)}`;
  return `${input}.${toBase64Url(sign(signer, utf8(input)))}`;
}

export function kidOf(signer: "fintech" | "bank"): string {
  return JSON.parse(readText("valid-three-customers", `${signer}.jwks.json`)).keys[0].kid;
}

/** Signs a payload as the fintech or the bank. */
export function signJws(typ: string, payload: Payload, signer: "fintech" | "bank" = "fintech"): string {
  return signBytes({ alg: "ES256", kid: kidOf(signer), typ }, canonicalBytes(payload), signer);
}

async function compact(preimage: Uint8Array<ArrayBuffer>, signer: Signer): Promise<Payload> {
  const signature = sign(signer, preimage);
  const s = BigInt(`0x${toHex(signature.slice(32))}`);
  const low = s > order / 2n ? order - s : s;
  return { digest: toHex(await sha256(preimage)), r: toHex(signature.slice(0, 32)), s: low.toString(16).padStart(64, "0") };
}

/** Signs a changed statement with a fresh compact signature. */
export async function signStatement(payload: Payload): Promise<string> {
  const value = { ...payload, compact: await compact(await statementPreimage(parseStatement(payload)), "fintech") };
  return signJws("pob-statement+jws", value);
}

/** Signs a changed attestation with a fresh compact signature. */
export async function signAttestation(payload: Payload): Promise<string> {
  const value = { ...payload, compact: await compact(await attestationPreimage(parseAttestation(payload)), "bank") };
  return signJws("pob-attestation+jws", value, "bank");
}
