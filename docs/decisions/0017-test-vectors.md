# 0017. Shared test vectors

- Status: accepted
- Date: 2026-11-28

## Context

Section 11 asks for shared vectors with identical reports, and for the contract to decide like the verifier on every vector. Section 10 gives `verifyInclusion` a checkpoint and no log. "Broken log chain" needs a log. Reports contain the verifier's name, so they cannot be identical as they are.

## Decision

- Vectors are in `spec/test-vectors/cases/{name}`. The layout is described in its README. There were 66 cases at first; ADR 0019 adds more.
- A case is a statement, a customer proof or a whole log. `OfflineProofVerifier` is the .NET form of `verifyInclusion`. It rebuilds the log entry from the statement, so the checkpoint must be the one of exactly that entry. `verifyLog` is added to the TypeScript API.
- The verifier's name is replaced by `pob-test-vectors` before reports are compared. Everything else is compared byte for byte, including details. Details are therefore part of the shared behavior.
- Only honest days have a ledger. From it, the checker recomputes the tree, the proof, the digests and the escrow plaintext.
- The private test keys are committed, as section 12 allows. They are used for nothing else. Their file mode is not checked, because Git does not keep it.
- Case files are written once and never overwritten.
- The contract sees the compact messages, not JSON. A case is `not_applicable` when its statement cannot be opened, or when only JSON is wrong: a signature over the JWS, a name, or a stored number that the contract recomputes. A test allows only those reasons. In all other cases the contract must refuse exactly when the verifier finds a fault in the statement, its attestations or its math.
- For every accepted statement, the stored digest, status and coverage must equal the verifier's, and `verifyInclusion` must give the verifier's answer for the path. The contract gets a leaf hash, so it does not know whose account it is.
- The registry never sees the program id in the JSON. It uses the id the program was registered with.
- `RegistryClient` has an internal way to post without its own checks, for these tests only. `VerifyInclusionAsync` is new and public.

## Consequences

- A change of a check's order or detail changes the vectors, and is seen in review.
- Vectors must be created again after a format change. Signatures then change in every case.
