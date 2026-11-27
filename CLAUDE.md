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

The test runner is Microsoft.Testing.Platform (see `global.json`), so use `dotnet test --solution` or `dotnet test --project`.

## Hard constraints (spec section 12)

1. No git push, tags, releases, package publishing or enabling GitHub Pages. Write workflows only. Commit only when the owner asks.
2. Public sources only. No employer or financial-institution code, data, names or internal knowledge. Fictional sample names only ("Acme Pay", "Example Bank, N.A.").
3. No real personal or financial data. All ledgers are generated. No real account or routing numbers.
4. Crypto from `System.Security.Cryptography` and WebCrypto only. No third-party crypto packages.
5. Offline by default; no telemetry. Time is always injected (`TimeProvider` in .NET, `now` in TypeScript).
6. Deterministic outputs (signature bytes excepted).
7. If the spec is silent or wrong, write an ADR in `docs/decisions/NNNN-title.md` and update `spec/SPEC.md` in the same change.
8. No TODO stubs, skipped tests, swallowed exceptions or weakened checks.
9. No em dashes in any docs, comments or CLI text. Plain language; short sentences.

## Code conventions

- .NET 10, nullable enabled, warnings as errors, central package management, `dotnet format` clean.
- Public APIs in `src/` have XML doc comments.
- Error codes match the check catalog in the spec.
- Secrets (private keys, `daily_secret`) are never logged.
