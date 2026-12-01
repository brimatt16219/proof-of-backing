# 0019. TypeScript chain reader

- Status: accepted
- Date: 2026-11-30

## Context

Section 9 puts chain access into `pob-verify-chain`, so that `pob-verify` has no dependencies. It does not say where the rules for comparing files with the registry belong, or how they are tested without a chain.

## Decision

- The rules are in `pob-verify`, behind a small `RegistryReader` interface, as in .NET. `pob-verify-chain` only reads, with viem. It sends no transactions and holds no keys.
- `verifyOnchain` is added, and `verifyInclusion` takes an optional `registry`. A statement that is not posted yet is pending, as in ADR 0015. The checkpoint is always checked.
- Vectors get a fourth kind, `onchain`. `registry.json` holds what a registry returns, so every implementation can be compared without a chain. There are 17 of them, 83 cases in all. Existing cases did not change.
- Tests in .NET and TypeScript post the same days to a real Anvil chain. Both must give the reports of those vectors.
- A contract error that means "not there", and an address without code, read as missing. Other contract errors are `chain.refused`. Endpoint problems are `chain.rpc`.
- A test compares the interface in `abi.ts` with the Foundry build.
- viem 2.58.8 is pinned. It brings its own cryptography for Ethereum. Protocol signatures and hashes still use WebCrypto only.
- .NET `OnchainVerifier` reports item totals that overflow as `statement.format`. Before, they ended the command with an error.

## Consequences

- Another chain library can be used by implementing two functions.
