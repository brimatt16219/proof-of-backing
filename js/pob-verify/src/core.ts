/** Errors, bytes, text encodings and amounts. */

/** A failure with a stable code, the same as in the .NET library. */
export class PobError extends Error {
  readonly code: string;

  constructor(code: string, message: string) {
    super(message);
    this.name = "PobError";
    this.code = code;
  }
}

/** Bytes that WebCrypto accepts. */
export type Bytes = Uint8Array<ArrayBuffer>;

const utf8Encoder = new TextEncoder();
const utf8Decoder = new TextDecoder("utf-8", { fatal: true, ignoreBOM: true });

/** Encodes text as UTF-8. Text with a lone surrogate is refused. */
export function utf8(text: string): Bytes {
  if (hasLoneSurrogate(text)) {
    throw new PobError("format.json", "Text is not valid UTF-16.");
  }
  return utf8Encoder.encode(text);
}

/** Decodes UTF-8 strictly, or returns null. */
export function tryDecodeUtf8(bytes: Uint8Array): string | null {
  try {
    return utf8Decoder.decode(bytes);
  } catch (error) {
    if (error instanceof TypeError) {
      return null;
    }
    throw error;
  }
}

/** Decodes ASCII. Other bytes become question marks, which no later step accepts. */
export function ascii(bytes: Uint8Array): string {
  let text = "";
  for (const byte of bytes) {
    text += byte < 0x80 ? String.fromCharCode(byte) : "?";
  }
  return text;
}

/** True when a high or low surrogate stands alone. */
export function hasLoneSurrogate(text: string): boolean {
  return /[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]/.test(text);
}

export function concat(...parts: readonly Uint8Array[]): Bytes {
  const output = new Uint8Array(parts.reduce((sum, part) => sum + part.length, 0));
  let offset = 0;
  for (const part of parts) {
    output.set(part, offset);
    offset += part.length;
  }
  return output;
}

export function equalBytes(a: Uint8Array, b: Uint8Array): boolean {
  return a.length === b.length && a.every((byte, i) => byte === b[i]);
}

export function toHex(bytes: Uint8Array): string {
  return Array.from(bytes, (byte) => byte.toString(16).padStart(2, "0")).join("");
}

/** Decodes lowercase hex of exactly the given length, or returns null. */
export function tryHex(text: string, byteLength: number): Bytes | null {
  if (text.length !== byteLength * 2 || !/^[0-9a-f]*$/.test(text)) {
    return null;
  }
  return Uint8Array.from({ length: byteLength }, (_, i) => Number.parseInt(text.slice(2 * i, 2 * i + 2), 16));
}

/** Decodes hex that a reader has checked already. */
export function fromHex(text: string): Bytes {
  const bytes = tryHex(text, text.length / 2);
  if (bytes === null) {
    throw new PobError("format.hex", `Expected ${text.length} lowercase hex characters.`);
  }
  return bytes;
}

const base64UrlAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

export function toBase64Url(bytes: Uint8Array): string {
  let text = "";
  for (let i = 0; i < bytes.length; i += 3) {
    const group = (bytes[i]! << 16) | ((bytes[i + 1] ?? 0) << 8) | (bytes[i + 2] ?? 0);
    const digits = Math.min(bytes.length - i, 3) + 1;
    for (let d = 0; d < digits; d++) {
      text += base64UrlAlphabet[(group >> (18 - 6 * d)) & 63];
    }
  }
  return text;
}

/** Decodes unpadded base64url. Only the canonical encoding of each byte string is accepted. */
export function tryBase64Url(text: string): Bytes | null {
  if (text.length % 4 === 1) {
    return null;
  }
  const output = new Uint8Array(Math.floor((text.length * 3) / 4));
  let buffer = 0;
  let bits = 0;
  let length = 0;
  for (const char of text) {
    const value = base64UrlAlphabet.indexOf(char);
    if (value < 0) {
      return null;
    }
    buffer = ((buffer << 6) | value) & 0xffffff;
    bits += 6;
    if (bits >= 8) {
      bits -= 8;
      output[length++] = (buffer >> bits) & 0xff;
    }
  }
  return (buffer & ((1 << bits) - 1)) === 0 ? output : null;
}

/** The largest amount, 2^62 - 1. */
export const maxAmount = (1n << 62n) - 1n;

/** Parses a canonical decimal amount, or returns null. */
export function tryAmount(text: string): bigint | null {
  if (!/^(0|[1-9][0-9]{0,18})$/.test(text)) {
    return null;
  }
  const value = BigInt(text);
  return value <= maxAmount ? value : null;
}

/** Adds amounts without wrapping. */
export function addAmounts(a: bigint, b: bigint): bigint {
  const sum = a + b;
  if (sum > maxAmount) {
    throw new PobError("amount.overflow", "Amount addition exceeds 2^62 - 1.");
  }
  return sum;
}

/** Subtracts amounts. The result may not be negative. */
export function subtractAmounts(a: bigint, b: bigint): bigint {
  if (b > a) {
    throw new PobError("amount.overflow", "Amount subtraction is below zero.");
  }
  return a - b;
}

/** Eight bytes, big-endian. */
export function u64(value: bigint): Bytes {
  const output = new Uint8Array(8);
  new DataView(output.buffer).setBigUint64(0, value);
  return output;
}

/** A 4-byte big-endian length and the UTF-8 bytes. */
export function lengthPrefixed(text: string): Bytes {
  const bytes = utf8(text);
  const length = new Uint8Array(4);
  new DataView(length.buffer).setUint32(0, bytes.length);
  return concat(length, bytes);
}
