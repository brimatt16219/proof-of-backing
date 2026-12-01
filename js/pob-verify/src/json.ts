/** Strict JSON parsing and RFC 8785 canonical JSON. */
import { type Bytes, equalBytes, hasLoneSurrogate, PobError, tryDecodeUtf8, utf8 } from "./core.ts";

/** A number as it was written. */
export class JsonNumber {
  readonly raw: string;

  constructor(raw: string) {
    this.raw = raw;
  }
}

/** A parsed object. Members keep their order. */
export type JsonObject = Map<string, Json>;

/** A parsed value. */
export type Json = null | boolean | string | JsonNumber | Json[] | JsonObject;

/** A value to write. */
export type Plain = null | boolean | string | number | readonly Plain[] | { readonly [name: string]: Plain };

/** JSON given by a caller: text, UTF-8 bytes, or an object that was already parsed. */
export type JsonInput = string | Uint8Array | object;

const maxDepth = 64;
const numberShape = /-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?/y;
const plainText = /[^"\\\u0000-\u001f]*/y;
const escapes: Readonly<Record<string, string>> = { '"': '"', "\\": "\\", "/": "/", b: "\b", f: "\f", n: "\n", r: "\r", t: "\t" };

/** Parses JSON strictly: no duplicate members, comments, trailing commas, byte order mark or lone surrogates. */
export function parseJson(input: JsonInput): Json {
  if (input instanceof Uint8Array) {
    if (input[0] === 0xef && input[1] === 0xbb && input[2] === 0xbf) {
      throw new PobError("format.json", "JSON must not start with a byte order mark.");
    }
    const text = tryDecodeUtf8(input);
    if (text === null) {
      throw invalid();
    }
    return new Parser(text).parse();
  }
  return new Parser(typeof input === "string" ? input : JSON.stringify(input)).parse();
}

function invalid(): PobError {
  return new PobError("format.json", "The text is not valid JSON.");
}

class Parser {
  readonly #text: string;
  #at = 0;

  constructor(text: string) {
    this.#text = text;
  }

  parse(): Json {
    const value = this.#value(0);
    this.#space();
    if (this.#at !== this.#text.length || hasLoneSurrogate(this.#text)) {
      throw invalid();
    }
    return value;
  }

  #space(): void {
    while (" \t\n\r".includes(this.#text[this.#at] ?? "x")) {
      this.#at++;
    }
  }

  #take(token: string): boolean {
    if (!this.#text.startsWith(token, this.#at)) {
      return false;
    }
    this.#at += token.length;
    return true;
  }

  #expect(token: string): void {
    if (!this.#take(token)) {
      throw invalid();
    }
  }

  #match(shape: RegExp): string {
    shape.lastIndex = this.#at;
    const match = shape.exec(this.#text);
    if (match === null) {
      throw invalid();
    }
    this.#at += match[0].length;
    return match[0];
  }

  #value(depth: number): Json {
    this.#space();
    switch (this.#text[this.#at]) {
      case "{":
        return this.#object(depth + 1);
      case "[":
        return this.#array(depth + 1);
      case '"':
        return this.#string();
      case "t":
        this.#expect("true");
        return true;
      case "f":
        this.#expect("false");
        return false;
      case "n":
        this.#expect("null");
        return null;
      default:
        return new JsonNumber(this.#match(numberShape));
    }
  }

  #object(depth: number): JsonObject {
    this.#enter(depth);
    const members: JsonObject = new Map();
    this.#space();
    if (this.#take("}")) {
      return members;
    }
    do {
      this.#space();
      if (this.#text[this.#at] !== '"') {
        throw invalid();
      }
      const name = this.#string();
      this.#space();
      this.#expect(":");
      const value = this.#value(depth);
      if (members.has(name)) {
        throw invalid();
      }
      members.set(name, value);
      this.#space();
    } while (this.#take(","));
    this.#expect("}");
    return members;
  }

  #array(depth: number): Json[] {
    this.#enter(depth);
    const items: Json[] = [];
    this.#space();
    if (this.#take("]")) {
      return items;
    }
    do {
      items.push(this.#value(depth));
      this.#space();
    } while (this.#take(","));
    this.#expect("]");
    return items;
  }

  #enter(depth: number): void {
    if (depth > maxDepth) {
      throw invalid();
    }
    this.#at++;
  }

  #string(): string {
    this.#at++;
    let value = "";
    for (;;) {
      value += this.#match(plainText);
      const next = this.#text[this.#at++];
      if (next === '"') {
        break;
      }
      if (next !== "\\") {
        throw invalid();
      }
      value += this.#escape();
    }
    if (hasLoneSurrogate(value)) {
      throw invalid();
    }
    return value;
  }

  #escape(): string {
    const kind = this.#text[this.#at++] ?? "";
    if (kind === "u") {
      const digits = this.#match(/[0-9a-fA-F]{4}/y);
      return String.fromCharCode(Number.parseInt(digits, 16));
    }
    const value = Object.hasOwn(escapes, kind) ? escapes[kind] : undefined;
    if (value === undefined) {
      throw invalid();
    }
    return value;
  }
}

/** The canonical text of a value (RFC 8785). */
export function canonicalText(value: Json | Plain): string {
  if (value === null || typeof value === "boolean") {
    return String(value);
  }
  if (typeof value === "string") {
    return quote(value);
  }
  if (typeof value === "number" || value instanceof JsonNumber) {
    const number = value instanceof JsonNumber ? Number(value.raw) : value;
    if (!Number.isFinite(number)) {
      throw new PobError("format.json", "Number is out of range.");
    }
    return String(number === 0 ? 0 : number);
  }
  if (Array.isArray(value)) {
    return `[${value.map((item: Json | Plain) => canonicalText(item)).join(",")}]`;
  }
  const members: [string, Json | Plain][] = value instanceof Map ? [...value] : Object.entries(value);
  // JavaScript compares strings by UTF-16 code units, as RFC 8785 requires.
  members.sort(([a], [b]) => (a < b ? -1 : 1));
  return `{${members.map(([name, member]) => `${quote(name)}:${canonicalText(member)}`).join(",")}}`;
}

/** The canonical bytes of a value. */
export function canonicalBytes(value: Json | Plain): Bytes {
  return utf8(canonicalText(value));
}

/** True when the bytes are strict JSON already in canonical form. */
export function isCanonical(bytes: Uint8Array): boolean {
  try {
    return equalBytes(canonicalBytes(parseJson(bytes)), bytes);
  } catch (error) {
    if (error instanceof PobError && error.code === "format.json") {
      return false;
    }
    throw error;
  }
}

/** JSON.stringify escapes exactly the characters RFC 8785 lists. Lone surrogates are refused when encoding. */
function quote(text: string): string {
  if (hasLoneSurrogate(text)) {
    throw new PobError("format.json", "Lone surrogate in string.");
  }
  return JSON.stringify(text);
}
