# CLAUDE.md

Conventions for agent sessions working on Proof of Backing (PoB). The specification in `spec/SPEC.md` is the source of truth.

## Resume

Read `docs/dev/PROGRESS.md` first. It lists the current phase, what is done, what is next and the open decisions.

## Build and test

```
dotnet build ProofOfBacking.slnx
dotnet test --solution ProofOfBacking.slnx
dotnet format ProofOfBacking.slnx --verify-no-changes
```

Contracts (Foundry 1.10.1, in `contracts/`):

```
npm ci --ignore-scripts
forge fmt --check
forge test
POB_EXPECT_P256_PRECOMPILE=true FOUNDRY_PROFILE=osaka forge test
forge coverage --ir-minimum --no-match-contract Invariant
slither . --fail-high
```

TypeScript (Node 22.18 or later, in `js/pob-verify/` first and then in `js/pob-verify-chain/`, which needs Foundry):

```
npm ci --ignore-scripts
npm run check
npm run coverage
npm run build
```

After a change in `js/`, run `npm run build` in `js/demo-app`, which writes the page bundle. The end-to-end tests need an installed Chrome, Chromium or Edge.

After a contract change, run `forge build` and `node export-artifacts.mjs` in `contracts/`. The .NET chain tests need Foundry.

The test runner is Microsoft.Testing.Platform (see `global.json`), so use `dotnet test --solution` or `dotnet test --project`.

Documentation: `node docs/build.mjs` builds the site into `docs/_site`, and `--check` also checks it. Reference, demo and some project pages are generated and not committed.

## Hard constraints (spec section 12)

1. No git push, tags, releases, package publishing or enabling GitHub Pages. Write workflows only. Commit only when the owner asks.
2. No mainnet and no real funds. Contracts run on local Anvil and Base Sepolia only. Deploy commands refuse mainnet chain ids. Never commit keys (the fixed test-vector keys are the only exception).
3. Public sources only. No employer or financial-institution code, data, names or internal knowledge. Fictional sample names only ("Acme Pay", "Example Bank, N.A.").
4. No real personal or financial data. All ledgers are generated. No real account or routing numbers.
5. Protocol crypto from `System.Security.Cryptography` and WebCrypto only. Solidity signature checks go through the P-256 precompile with OpenZeppelin `P256`.
6. Offline by default; no telemetry. Time is always injected (`TimeProvider` in .NET, `now` in TypeScript).
7. Deterministic outputs (signature bytes excepted).
8. If the spec is silent or wrong, write an ADR in `docs/decisions/NNNN-title.md` and update `spec/SPEC.md` in the same change.
9. No TODO stubs, skipped tests, swallowed exceptions or weakened checks.
10. No em dashes in any docs, comments or CLI text. Plain language; short sentences.

## Code conventions

- .NET 10, nullable enabled, warnings as errors, central package management, `dotnet format` clean.
- Public APIs in `src/` have XML doc comments.
- Error codes match the check catalog in the spec.
- Secrets (private keys, `daily_secret`) are never logged.
