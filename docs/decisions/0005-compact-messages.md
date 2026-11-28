# 0005. Compact message details

- Status: accepted
- Date: 2026-11-28

## Context

Spec section 6 defines compact digests and raw P-256 signatures for contracts. Five details were open:

1. Whether the digest is hashed again by ECDSA.
2. Whether high-s signatures are accepted. OpenZeppelin `P256` rejects them, while .NET and WebCrypto accept them, so the verifiers and the contract would disagree.
3. `program_key` and `fbo_key` have no domain tag, while section 3 says every hash input starts with one.
4. Which bytes `SHA256(nonce)` covers.
5. How `as_of_unix` treats fractional seconds and what the first `prev_statement_digest` is.

## Decision

1. The digest is the ECDSA message hash. It is not hashed again. Signing the preimage with ES256 gives the same result, so WebCrypto and any `ISigner` can be used.
2. Signers normalize to low-s (`s <= n/2`). All verifiers reject high-s, and `r` or `s` outside the valid range. This was checked against `_isProperSignature` in OpenZeppelin Contracts `P256.sol`.
3. The two keys stay as section 6 defines them. They start with a 4-byte length, whose first byte is 0 for any id under 16 MiB, while every tagged input starts with `p`. The two kinds of input cannot collide.
4. `SHA256(nonce)` covers the UTF-8 bytes of the JSON string. A nonce is exactly 16 lowercase hex characters, so it cannot start with `p` either. The format parser enforces this in phase 3.
5. `as_of` has whole seconds only and is not before 1970. The first statement uses 32 zero bytes as `prev_statement_digest`, like the log.

Section 3 lists the `pob/0.1/attest` and `pob/0.1/stmt` tags.

## Consequences

- .NET, TypeScript and Solidity accept exactly the same signatures.
- The failure codes are `compact.format`, `compact.digest` and `compact.signature`.
