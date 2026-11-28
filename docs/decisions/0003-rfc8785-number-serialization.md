# 0003. RFC 8785 number serialization check

- Status: accepted
- Date: 2026-11-26

## Context

Spec section 14 asks the build to confirm that the canonicalizer serializes JSON numbers exactly as RFC 8785 specifies. PoB keeps amounts as strings, so only integers such as `tree_size`, `seq`, `record_count` and basis points are JSON numbers.

## Decision

`Pob.Core.Json.EcmaNumber` formats IEEE 754 doubles with the ECMAScript `Number.prototype.toString` algorithm, using .NET's shortest round-trip digits. It passes every value in RFC 8785 Appendix B, the section 3.2.2 example, and a property test that every finite double round-trips. NaN and infinities are rejected.

Integers up to 2^53 serialize exactly as their decimal digits. PoB formats keep every JSON number in that range, and the JSON Schemas (phase 3) will bound them.

## Consequences

- The .NET and TypeScript canonicalizers agree on numbers, since TypeScript uses the native `Number.prototype.toString`.
- An integer above 2^53 would lose precision, so schemas and parsers must reject such values instead of rounding them.
