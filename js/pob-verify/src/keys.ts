/** SHA-256, keys and JWS, all through WebCrypto. */
import { type Bytes, PobError, toBase64Url, tryBase64Url, utf8 } from "./core.ts";
import { canonicalBytes, isCanonical, type Json, type JsonInput, parseJson } from "./json.ts";

const ecdsa = { name: "ECDSA", namedCurve: "P-256" } as const;
const es256 = { name: "ECDSA", hash: "SHA-256" } as const;
const allowedMembers = new Set(["kty", "crv", "x", "y", "kid", "alg", "use"]);

export async function sha256(bytes: Bytes): Promise<Bytes> {
  return new Uint8Array(await crypto.subtle.digest("SHA-256", bytes));
}

/** A public P-256 key. */
export interface VerifyKey {
  /** The RFC 7638 thumbprint. */
  readonly kid: string;

  /** The coordinates, 32 bytes each. */
  readonly x: Bytes;
  readonly y: Bytes;

  /** Checks a 64-byte `r || s` signature over the SHA-256 of the data. */
  verify(signature: Bytes, data: Bytes): Promise<boolean>;
}

/** A set of keys by thumbprint. */
export class KeySet {
  readonly #keys: ReadonlyMap<string, VerifyKey>;

  private constructor(keys: ReadonlyMap<string, VerifyKey>) {
    this.#keys = keys;
  }

  /** Parses a JWKS strictly: an object with exactly one member, `keys`. */
  static async parse(input: JsonInput): Promise<KeySet> {
    return KeySet.fromJson(parseJson(input));
  }

  static async fromJson(value: Json): Promise<KeySet> {
    if (!(value instanceof Map)) {
      throw jwkError("A JWKS must be a JSON object.");
    }
    for (const name of value.keys()) {
      if (name !== "keys") {
        throw jwkError(`Unknown JWKS member "${name}".`);
      }
    }
    const list = value.get("keys");
    if (!Array.isArray(list)) {
      throw jwkError('A JWKS must have a "keys" array.');
    }
    const keys = new Map<string, VerifyKey>();
    for (const item of list) {
      const key = await parseJwk(item);
      if (keys.has(key.kid)) {
        throw jwkError("A JWKS must not list the same key twice.");
      }
      keys.set(key.kid, key);
    }
    return new KeySet(keys);
  }

  /** Every key, in document order. */
  all(): readonly VerifyKey[] {
    return [...this.#keys.values()];
  }

  find(kid: string): VerifyKey | undefined {
    return this.#keys.get(kid);
  }
}

/** The RFC 7638 thumbprint of a P-256 key. */
export async function keyThumbprint(x: Uint8Array, y: Uint8Array): Promise<string> {
  return toBase64Url(await sha256(canonicalBytes({ crv: "P-256", kty: "EC", x: toBase64Url(x), y: toBase64Url(y) })));
}

async function parseJwk(value: Json): Promise<VerifyKey> {
  if (!(value instanceof Map)) {
    throw jwkError("A JWK must be a JSON object.");
  }
  const members = new Map<string, string>();
  for (const [name, member] of value) {
    if (name === "d") {
      throw jwkError('A public key set must not contain private key material ("d").');
    }
    if (!allowedMembers.has(name)) {
      throw jwkError(`Unknown JWK member "${name}".`);
    }
    if (typeof member !== "string") {
      throw jwkError(`JWK member "${name}" must be a string.`);
    }
    members.set(name, member);
  }
  if (members.get("kty") !== "EC" || members.get("crv") !== "P-256") {
    throw jwkError("Only EC P-256 keys are supported.");
  }
  const x = members.get("x");
  const y = members.get("y");
  if (x === undefined || y === undefined) {
    throw jwkError("A JWK must have x and y.");
  }
  const xBytes = tryBase64Url(x);
  const yBytes = tryBase64Url(y);
  if (xBytes?.length !== 32 || yBytes?.length !== 32) {
    throw jwkError("x and y must be canonical base64url of 32 bytes.");
  }
  if ((members.get("alg") ?? "ES256") !== "ES256") {
    throw jwkError("alg must be ES256.");
  }
  if ((members.get("use") ?? "sig") !== "sig") {
    throw jwkError("use must be sig.");
  }
  const kid = await keyThumbprint(xBytes, yBytes);
  if ((members.get("kid") ?? kid) !== kid) {
    throw jwkError("kid must equal the RFC 7638 thumbprint of the key.");
  }
  const key = await importKey(x, y);
  return {
    kid,
    x: xBytes,
    y: yBytes,
    verify: (signature, data) => crypto.subtle.verify(es256, key, signature, data),
  };
}

async function importKey(x: string, y: string): Promise<CryptoKey> {
  try {
    return await crypto.subtle.importKey("jwk", { kty: "EC", crv: "P-256", x, y }, ecdsa, false, ["verify"]);
  } catch (error) {
    // Points that are not on the curve are a DataError.
    if (error instanceof DOMException) {
      throw jwkError("The JWK is not a valid P-256 public key.");
    }
    throw error;
  }
}

function jwkError(message: string): PobError {
  return new PobError("format.jwk", message);
}

/** A JWS that was verified, or why it was not. */
export type JwsResult =
  | { readonly valid: true; readonly payload: Bytes; readonly key: VerifyKey }
  | { readonly valid: false; readonly code: string; readonly detail: string };

/** Verifies a PoB JWS: format, header profile and `typ`, key, signature and canonical payload. */
export async function verifyJws(compact: string, typ: string, keys: KeySet): Promise<JwsResult> {
  const segments = compact.split(".");
  if (segments.length !== 3 || segments.some((segment) => segment.length === 0)) {
    return failed("jws.format", "A JWS compact string has exactly three non-empty segments.");
  }
  const [header, payload, signature] = segments.map(tryBase64Url);
  if (!header || !payload || !signature) {
    return failed("jws.format", "Each JWS segment must be canonical unpadded base64url.");
  }
  const { kid, error } = readHeader(header, typ);
  if (error !== null) {
    return failed("jws.header", error);
  }
  const key = keys.find(kid);
  if (key === undefined) {
    return failed("jws.kid", `Key ${kid} is not in the trusted key set.`);
  }
  if (signature.length !== 64 || !(await key.verify(signature, utf8(`${segments[0]}.${segments[1]}`)))) {
    return failed("jws.signature", "The signature does not verify.");
  }
  if (!isCanonical(payload)) {
    return failed("format.canonical", "The payload is not RFC 8785 canonical JSON.");
  }
  return { valid: true, payload, key };
}

function failed(code: string, detail: string): JwsResult {
  return { valid: false, code, detail };
}

function readHeader(bytes: Bytes, typ: string): { kid: string; error: string | null } {
  if (!isCanonical(bytes)) {
    return { kid: "", error: "The protected header must be canonical JSON." };
  }
  const header = parseJson(bytes);
  if (!(header instanceof Map)) {
    return { kid: "", error: "The protected header must be a JSON object." };
  }
  for (const [name, value] of header) {
    if (typeof value !== "string") {
      return { kid: "", error: `Header member "${name}" must be a string.` };
    }
    if (name !== "alg" && name !== "kid" && name !== "typ") {
      return { kid: "", error: `Header member "${name}" is not allowed.` };
    }
  }
  if (header.get("alg") !== "ES256") {
    return { kid: "", error: "alg must be ES256." };
  }
  const kid = header.get("kid");
  if (typeof kid !== "string" || kid === "") {
    return { kid: "", error: "kid is required." };
  }
  return { kid, error: header.get("typ") === typ ? null : `typ must be ${typ}.` };
}
