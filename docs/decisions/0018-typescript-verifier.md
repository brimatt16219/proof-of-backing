# 0018. TypeScript verifier

- Status: accepted
- Date: 2026-11-30

## Context

Section 10 gives `pob-verify` parsed keys and a `Date`. Reports must equal the .NET ones byte for byte, details included. A `Date` has no offset, but `verified_at` has one. The platform's JSON parser keeps the last of two equal members and drops how a number was written.

## Decision

- `now` is a `Date` or an RFC 3339 string. A string keeps its offset. A `Date` is written in UTC.
- JSON inputs are text, bytes or parsed objects. The library has its own strict parser, with the rules of ADR 0002. Text and bytes are safer than objects.
- Members are read in the same order as in .NET, and messages are the same, because details are compared.
- JSON that cannot be parsed has one fixed message in both libraries. .NET put the platform's message into the report before, which no other implementation could match.
- .NET now refuses invalid UTF-8 and lone surrogates when it parses. Before, a lone surrogate in a member name could end in an unexpected error instead of a refusal.
- WebCrypto hashes the message itself. The compact digest is the hash of the preimage, so the preimage is what is verified.
- `checkInclusion` returns the statement and the proof as well. `verifyInclusion` returns the report only.
- `spec/test-vectors/primitives.json` lists JSON texts, timestamps, amounts and base64url that both libraries must read or refuse alike.
- Tests run on the TypeScript source with `node:test`, so Node 22.18 or later is needed. The build only removes types. TypeScript 7.0.2 and `@types/node` are the only development packages. They are pinned, and install scripts are off.
- The package is marked private, so it cannot be published by accident. The owner decides on the name first (T-01).

## Consequences

- A new message or a new reading order must be changed in both libraries.
