# Build progress

Resume from this file. The spec is `spec/SPEC.md`. The owner commits each piece by hand, so work stops after every piece for a commit.

## Current state

- Phase: 0 (scaffold) complete.
- Next: piece 2, phase 1 primitives.

## Pieces

Each piece is one commit. Phases follow spec section 13; large phases are split.

| Piece | Phase | Content | State |
| --- | --- | --- | --- |
| 1 | 0 | Scaffold: solution, projects, build props, CI skeleton, CLAUDE.md, this file | done |
| 2 | 1 | Primitives: amounts, RFC 8785 canonical JSON, tagged hashing, HMAC, HKDF, JWS ES256, JWKS and thumbprints, with RFC known-answer tests | next |
| 3 | 2 | Merkle sum tree: leaves, padding tiers, ordering, proofs, property tests, 1M benchmark | |
| 4 | 3 | Formats: models, strict parsing, JSON Schemas, reconciliation math and statuses, check catalog | |
| 5 | 4 | Publisher, bank simulator with fault injection, one-day publish layout | |
| 6 | 5 | Statement log, checkpoints, co-signatures, witness state, fork evidence | |
| 7 | 6 | Escrow envelope, escrow open, recovery check | |
| 8 | 7 | Verifier and auditor mode | |
| 9 | 7 | `pob` CLI: every command, exit codes, `--json` | |
| 10 | 3/7 | Shared test vectors: `pob vectors generate` and `check`, committed fixed keys | |
| 11 | 8 | TypeScript verifier `js/pob-verify` with vector parity | |
| 12 | 9 | Demo scenarios and end-to-end tests, performance report | |
| 13 | 10 | Docs site (docfx, matching l3lint), playground, docs workflow, link and accessibility checks | |
| 14 | 11 | Hardening, README and project files, final review, final report | |

## Done

- Piece 1: .NET 10 solution `ProofOfBacking.slnx` with the six source and six test projects from spec section 9. Shared build settings copied from l3lint (warnings as errors, latest-recommended analyzers, central packages, lock files). CI skeleton in `.github/workflows/ci.yml`. ADR 0001.

## Open decisions

- Docs generator: `../l3lint` exists and uses docfx, so the docs site will use docfx with the same theme and Pages workflow (ADR to be written in piece 13).
- `Pob.BankSim` is an ASP.NET Core app referenced by the CLI so `pob bank-sim serve` can host it in process (to confirm in piece 5).

## ADRs

- 0001: Keep employer names out of the repository.
