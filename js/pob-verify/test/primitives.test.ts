/** Encodings that every implementation must accept and refuse alike. The .NET tests read the same file. */
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { test } from "node:test";
import { addAmounts, fromHex, hasLoneSurrogate, maxAmount, PobError, subtractAmounts, toBase64Url, toHex, tryAmount, tryBase64Url, tryHex, utf8 } from "../src/core.ts";
import { canonicalText, isCanonical, JsonNumber, parseJson } from "../src/json.ts";
import { Timestamp } from "../src/timestamp.ts";

interface Shared {
  readonly json: { readonly text: string; readonly canonical: string }[];
  readonly bad_json: string[];
  readonly json_without_canonical_form: string[];
  readonly timestamps: { readonly text: string; readonly unix: number; readonly day: number }[];
  readonly bad_timestamps: string[];
  readonly amounts: string[];
  readonly bad_amounts: string[];
  readonly base64url: { readonly text: string; readonly hex: string }[];
  readonly bad_base64url: string[];
}

const shared: Shared = JSON.parse(readFileSync(join(import.meta.dirname, "../../../spec/test-vectors/primitives.json"), "utf8"));
const bytes = (text: string) => new TextEncoder().encode(text);
const invalid = (message: string) => (error: unknown) => error instanceof PobError && error.code === "format.json" && error.message === message;

test("JSON has the same canonical form", () => {
  for (const { text, canonical } of shared.json) {
    assert.equal(canonicalText(parseJson(bytes(text))), canonical);
    assert.equal(canonicalText(parseJson(text)), canonical);
    assert.equal(isCanonical(bytes(canonical)), true, canonical);
    assert.equal(isCanonical(bytes(text)), text === canonical, text);
  }
});

test("bad JSON is refused with one message", () => {
  for (const text of shared.bad_json) {
    const bom = text.startsWith("\uFEFF");
    assert.throws(() => parseJson(bytes(text)), invalid(bom ? "JSON must not start with a byte order mark." : "The text is not valid JSON."), text);
    assert.equal(isCanonical(bytes(text)), false, text);
  }
  for (const text of shared.json_without_canonical_form) {
    assert.ok(parseJson(text) instanceof JsonNumber);
    assert.equal(isCanonical(bytes(text)), false, text);
  }
  for (const notUtf8 of [[0x22, 0xc3, 0x28, 0x22], [0xff], [0x22, 0xed, 0xa0, 0x80, 0x22]]) {
    assert.throws(() => parseJson(Uint8Array.from(notUtf8)), invalid("The text is not valid JSON."));
  }
});

test("objects given by a caller are read like text", () => {
  assert.equal(canonicalText(parseJson({ b: [1, "x"], a: null })), '{"a":null,"b":[1,"x"]}');
});

test("plain values are written canonically, and lone surrogates are refused", () => {
  assert.equal(canonicalText({ b: -0, a: [true, "\u20ac"] }), '{"a":[true,"\u20ac"],"b":0}');
  assert.throws(() => canonicalText("\ud800"), invalid("Lone surrogate in string."));
  assert.throws(() => utf8("\udc00"), invalid("Text is not valid UTF-16."));
  assert.equal(hasLoneSurrogate("a\u{1F600}b"), false);
});

test("timestamps are read alike", () => {
  for (const { text, unix, day } of shared.timestamps) {
    const value = Timestamp.tryParse(text);
    assert.deepEqual([value?.unixSeconds, value?.dayNumber()], [unix, day], text);
  }
  for (const text of shared.bad_timestamps) {
    assert.equal(Timestamp.tryParse(text), null, text);
  }
});

test("the time of a check is written like the .NET verifier writes it", () => {
  assert.equal(Timestamp.fromNow(new Date(1768539599999)).text, "2026-01-16T04:59:59+00:00");
  assert.equal(Timestamp.fromNow("2026-01-16T04:59:59Z").text, "2026-01-16T04:59:59+00:00");
  assert.equal(Timestamp.fromNow("2026-01-15T23:59:59-05:00").text, "2026-01-15T23:59:59-05:00");
  assert.throws(() => Timestamp.fromNow("yesterday"), PobError);
});

test("amounts and base64url are read alike", () => {
  for (const text of shared.amounts) {
    assert.equal(String(tryAmount(text)), text);
  }
  for (const text of shared.bad_amounts) {
    assert.equal(tryAmount(text), null, text);
  }
  for (const { text, hex } of shared.base64url) {
    assert.equal(toHex(tryBase64Url(text)!), hex);
    assert.equal(toBase64Url(fromHex(hex)), text);
  }
  for (const text of shared.bad_base64url) {
    assert.equal(tryBase64Url(text), null, JSON.stringify(text));
  }
});

test("amounts never wrap", () => {
  assert.equal(addAmounts(maxAmount, 0n), maxAmount);
  assert.throws(() => addAmounts(maxAmount, 1n), { code: "amount.overflow" });
  assert.equal(subtractAmounts(1n, 1n), 0n);
  assert.throws(() => subtractAmounts(0n, 1n), { code: "amount.overflow" });
});

test("hex is lowercase and of the right length", () => {
  assert.deepEqual(tryHex("00ff", 2), Uint8Array.of(0, 255));
  for (const text of ["00FF", "00f", "00ff00", "zzzz"]) {
    assert.equal(tryHex(text, 2), null);
  }
  assert.throws(() => fromHex("XY"), { code: "format.hex" });
});
