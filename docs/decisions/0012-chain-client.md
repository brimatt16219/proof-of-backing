# 0012. Chain client

- Status: accepted
- Date: 2026-11-28

## Context

Section 10 lists the `pob chain` commands but leaves open how the bank's consent (ADR 0011) reaches the fintech, how a verifier finds a program, what counts as final, and how keys and chains are limited.

## Decision

- Sending is limited to an allow list of chain ids, 31337 and 84532, checked before the account key is used. The account signs for that chain id only. Reading works on any chain.
- The account key comes from `--key <file>` or the `POB_CHAIN_KEY` environment variable, and is never printed. Key files readable by group or others are refused on Unix.
- `pob chain approve-program` is a new command for the bank. It writes a `pob.program-approval` file with the bank's signature. `register-program` reads it. The bank's key and the fintech's key never need to be in one place.
- Verifiers find a program by trying each published fintech key with each published bank key. This works because published keys are never removed. It needs no event scan, which public endpoints limit.
- A statement is final when the registry returns it at the `finalized` block. Until then `chain.finality` is `pending_onchain`. A day that is published but not posted is pending too.
- `pob verify onchain` takes `--public-dir` and `--registry`. It compares the program, every statement's digest and stored fields, gaps and finality. It uses the latest onchain status for coverage.
- The check `chain.program` is added to the catalog.
- Contract errors are reported by name with `chain.refused`. Endpoint problems are `chain.rpc`.
- A transaction that is not included within three minutes is reported with its hash. It is not sent again.
- The ABI and bytecode are exported from the Foundry build into `src/Pob.Chain/Contracts`. CI checks that they match. Bytecode metadata is off, so builds are the same everywhere.
- Nethereum 7.1.0 brings its own cryptography for Ethereum accounts. Protocol signatures do not use it.
- Tests start Anvil with a random account, so no account key is stored in the repository. Without Foundry they fail; they are not skipped.

## Consequences

- `Pob.Verifier` depends on the `IRegistryReader` interface only, not on Nethereum.
- Setting up a program takes one step by the bank and one by the fintech.
