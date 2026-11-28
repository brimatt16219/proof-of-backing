# 0002. Strict JWS and JWK profile

- Status: accepted
- Date: 2026-11-26

## Context

Spec section 4 shows JWS protected headers as `{"alg":"ES256","typ":"...","kid":"..."}` and section 3 says every signed JSON object is canonicalized. It does not say whether the header itself must be canonical, which header members are allowed, how strictly base64url is decoded, or whether a JWKS `kid` has to match the key. Loose rules here would let two different byte strings carry the same signed meaning, or let a verifier pick the wrong key.

## Decision

- The protected header is the RFC 8785 canonical JSON of exactly `alg`, `kid` and `typ`. Its serialized order is therefore `alg`, `kid`, `typ`. Any other member (including `crit`), a missing `kid`, or a non-canonical header fails with `jws.header`.
- `alg` must be `ES256`. Signatures are 64 bytes (`r || s`).
- Base64url is unpadded and must be the canonical encoding (no padding, no non-zero trailing bits).
- JWKs are EC P-256 only, with members limited to `kty`, `crv`, `x`, `y`, `kid`, `alg` and `use`. When present, `kid` must equal the RFC 7638 thumbprint, `alg` must be `ES256` and `use` must be `sig`. A private member `d` is rejected. Off-curve points are rejected.
- Keys are looked up by thumbprint. A JWKS listing the same key twice is rejected.
- The payload must be canonical JSON. Verification order is format, header, key, signature, payload form, so the first failing check is reported.

## Consequences

- Every signed PoB object has exactly one valid encoding, which keeps `statement_id` and other hashes stable.
- Generic JWS libraries that add header members cannot produce PoB objects. That is acceptable because v0.1 ships its own signer.
- The TypeScript verifier must implement the same rules (phase 8).
