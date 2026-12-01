/** Strict reading of PoB objects. Messages are the same as in the .NET library, because reports carry them. */
import { fromHex, PobError, tryAmount, tryBase64Url, tryHex } from "./core.ts";
import { type Json, type JsonInput, JsonNumber, parseJson } from "./json.ts";
import { Timestamp } from "./timestamp.ts";

/** The largest tree size, 2^24 leaves. */
export const maxTreeSize = 1 << 24;

const idShape = /^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$/;
const jwsShape = /^[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+$/;

/** Reads one object: every member must be read exactly as its type requires, and no other member may be left. */
export class ObjectReader {
  readonly #path: string;
  readonly #members: Map<string, Json>;

  constructor(value: Json, path: string) {
    this.#path = path;
    if (!(value instanceof Map)) {
      throw this.fail("", "must be an object");
    }
    this.#members = new Map(value);
  }

  /** Parses a document, checks `v` and `typ`, reads the rest and refuses unknown members. */
  static document<T>(input: JsonInput, typ: string, read: (r: ObjectReader) => T): T {
    const reader = new ObjectReader(parseJson(input), typ);
    reader.#constant("v", "pob/0.1");
    reader.#constant("typ", typ);
    return reader.#finish(read);
  }

  #finish<T>(read: (r: ObjectReader) => T): T {
    const value = read(this);
    const [extra] = [...this.#members.keys()].sort();
    if (extra !== undefined) {
      throw this.fail(extra, "is not allowed");
    }
    return value;
  }

  take(name: string): Json {
    const value = this.#members.get(name);
    if (value === undefined) {
      throw this.fail(name, "is required");
    }
    this.#members.delete(name);
    return value;
  }

  string(name: string): string {
    return this.#asString(this.take(name), name);
  }

  #asString(value: Json, name: string): string {
    if (typeof value !== "string") {
      throw this.fail(name, "must be a string");
    }
    return value;
  }

  #constant(name: string, expected: string): void {
    if (this.string(name) !== expected) {
      throw this.fail(name, `must be "${expected}"`);
    }
  }

  oneOf<T extends string>(name: string, ...allowed: readonly T[]): T {
    const value = this.string(name);
    const found = allowed.find((option) => option === value);
    if (found === undefined) {
      throw this.fail(name, "has an unknown value");
    }
    return found;
  }

  /** Text without control characters, counted in Unicode code points. */
  text(name: string, min: number, max: number): string {
    const value = this.string(name);
    const length = [...value].length;
    if (length < min || length > max || /[\u0000-\u001f\u007f-\u009f]/.test(value)) {
      throw this.fail(name, `must be ${min} to ${max} characters without control characters`);
    }
    return value;
  }

  id(name: string): string {
    return this.asId(this.string(name), name);
  }

  asId(value: string, name: string): string {
    if (!idShape.test(value)) {
      throw this.fail(name, "must be 1 to 64 letters, digits, dots, underscores or hyphens, starting with a letter or digit");
    }
    return value;
  }

  currency(name: string): string {
    const value = this.string(name);
    if (!/^[A-Z]{3}$/.test(value)) {
      throw this.fail(name, "must be a three-letter currency code");
    }
    return value;
  }

  amount(name: string): bigint {
    const value = tryAmount(this.string(name));
    if (value === null) {
      throw this.fail(name, "must be a canonical amount string");
    }
    return value;
  }

  hexText(name: string, bytes = 32): string {
    const value = this.string(name);
    if (tryHex(value, bytes) === null) {
      throw this.fail(name, `must be ${bytes * 2} lowercase hex characters`);
    }
    return value;
  }

  hex(name: string) {
    return fromHex(this.hexText(name));
  }

  kid(name: string): string {
    const value = this.string(name);
    if (tryBase64Url(value)?.length !== 32) {
      throw this.fail(name, "must be a JWK thumbprint");
    }
    return value;
  }

  time(name: string): Timestamp {
    const value = Timestamp.tryParse(this.string(name));
    if (value === null) {
      throw this.fail(name, "must be an RFC 3339 timestamp with whole seconds and an offset");
    }
    return value;
  }

  /** An integer written as plain digits. */
  integer(name: string, min = 0, max = Number.MAX_SAFE_INTEGER): number {
    const value = this.take(name);
    if (value instanceof JsonNumber && /^(0|[1-9][0-9]*)$/.test(value.raw)) {
      const number = Number(value.raw);
      if (number >= min && number <= max && BigInt(value.raw) <= BigInt(max)) {
        return number;
      }
    }
    throw this.fail(name, `must be an integer from ${min} to ${max}`);
  }

  /** A power of two from 1 to the largest tree size. */
  treeSize(name: string): number {
    const value = this.integer(name, 1, maxTreeSize);
    if ((value & (value - 1)) !== 0) {
      throw this.fail(name, "must be a power of two");
    }
    return value;
  }

  object<T>(name: string, read: (r: ObjectReader) => T): T {
    return new ObjectReader(this.take(name), `${this.#path}.${name}`).#finish(read);
  }

  #array<T>(name: string, min: number, max: number, read: (item: Json, path: string) => T): T[] {
    const value = this.take(name);
    if (!Array.isArray(value) || value.length < min || value.length > max) {
      throw this.fail(name, `must be an array of ${min} to ${max} items`);
    }
    return value.map((item, i) => read(item, `${name}[${i}]`));
  }

  objects<T>(name: string, min: number, max: number, read: (r: ObjectReader) => T): T[] {
    return this.#array(name, min, max, (item, path) => new ObjectReader(item, `${this.#path}.${path}`).#finish(read));
  }

  ids(name: string, min: number, max: number): string[] {
    return this.unique(name, this.#array(name, min, max, (item, path) => this.asId(this.#asString(item, path), path)), (id) => id);
  }

  jwsList(name: string, min: number, max: number): string[] {
    return this.#array(name, min, max, (item, path) => {
      const value = this.#asString(item, path);
      if (!jwsShape.test(value)) {
        throw this.fail(path, "must be a JWS compact string");
      }
      return value;
    });
  }

  unique<T>(name: string, items: T[], key: (item: T) => string): T[] {
    if (new Set(items.map(key)).size !== items.length) {
      throw this.fail(name, "must not repeat an entry");
    }
    return items;
  }

  /** Runs a parser from another layer and reports its failure as a schema error at this member. */
  wrap<T>(name: string, parse: (value: Json) => T): T {
    const value = this.take(name);
    try {
      return parse(value);
    } catch (error) {
      if (error instanceof PobError && error.code !== "format.schema") {
        throw new PobError("format.schema", `${this.#path}.${name}: ${error.message}`);
      }
      throw error;
    }
  }

  fail(name: string, problem: string): PobError {
    return new PobError("format.schema", name === "" ? `${this.#path} ${problem}.` : `${this.#path}.${name} ${problem}.`);
  }
}
