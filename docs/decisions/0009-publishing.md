# 0009. Publishing and the bank simulator

- Status: accepted
- Date: 2026-11-28

## Context

The spec fixes the public file layout and the `pob publish` options. It leaves open the private file names, what happens to the daily secret, how a half-finished publish is handled, key rotation, and which parts of a publish are repeatable.

## Decision

- Proofs are written to `{proofs-out}/{program_id}/{seq}/{acct}.json` and bundles to `{escrow-out}/{program_id}/{seq}.escrow.json`, with mode 600 on Unix. The account commitment is a safe file name; a `customer_ref` may not be.
- The daily secret is only kept inside the escrow bundle. It is zeroed in memory and never written in plaintext, because all proofs are made during the publish.
- Inputs are checked before anything is written: program, log, cutoff, items, attestations and ledger. Every output path must be new.
- Private files are written first and the log entry last. `checkpoints/latest.jws` follows it. If a publish stops halfway, the day is not in the log. The next run refuses with `publish.exists` until the operator has looked at the leftover files and removed them.
- A cutoff in the future, or not after the previous one, is refused.
- `program.public.json` cannot change. A changed policy or account list needs a new program id, so that old days stay verifiable.
- New fintech and bank keys are added to the published JWKS files. Old keys stay.
- An attestation's `as_of` must be the same text as the statement's.
- The escrow recipient key is a JWK without `alg` and `use`, so a signing key cannot be used by mistake.
- Escrow encryption always uses fresh random values. The bundle, its hash and the statement id therefore differ between runs, like signature bytes. The tree, proof paths and amounts do not.
- A statement with status FAIL is still published. `pob publish` then exits with 2.
- Fetching attestations does not follow redirects and reads at most 1 MiB.
- `cutoff_time_zone` is information for people. The offset in `--as-of` decides.
- The escrow cipher and plaintext format are built in phase 4, because the statement needs the bundle hash. The recovery check stays in phase 7.
- The bank simulator listens on 127.0.0.1 only, since none of its routes are authenticated. It refuses future cutoffs with 409. Its state file is not a protocol format.
- A missing input file exits with 64. An unexpected failure exits with 70, never 1, because 1 means WARN.

## Consequences

- A published day is never overwritten.
- Operators must handle leftovers by hand, which is safer than guessing.
