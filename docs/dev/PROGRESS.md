# Build progress

Resume from this file. The spec is `spec/SPEC.md`. The owner commits each piece by hand, so work stops after every piece for a commit.

## Current state

- Phase: 12 (docs site) complete. Phases 0 to 11 are complete.
- Next: piece 19, hardening, README, NOTICE, release workflow and the final report. NOTICE must list the bundled MIT packages (piece 19). Foundry 1.10.1 is in `~/.foundry/bin` and Slither 0.11.6 in `~/.slither-venv`. Neither is on PATH.

## Pieces

Each piece is one commit. Phases follow spec section 13; large phases are split.

| Piece | Phase | Content | State |
| --- | --- | --- | --- |
| 1 | 0 | Scaffold: solution, projects, build props, CI skeleton, CLAUDE.md, this file | done |
| 2 | 1 | Primitives with RFC known-answer tests | done |
| 2b | 0 and 1 | Revised spec: compact digests and signatures, new projects, ADRs 0004 and 0005 | done |
| 3 | 2 | Merkle sum tree: leaves, padding tiers, ordering, proofs, property tests, 1M benchmark | done |
| 4 | 3 | Formats: models, strict parsing, JSON Schemas, reconciliation math and statuses, check catalog | done |
| 5 | 4 | Publisher, bank simulator with fault injection, one-day publish with compact signatures | done |
| 6 | 0 and 5 | Foundry project, `MerkleSum`, `BankDirectory`, unit tests, CI jobs | done |
| 7 | 5 | `PobRegistry`, fuzz, invariant and precompile tests, Slither, gas report, deploy scripts | done |
| 8 | 6 | `Pob.Chain` with Nethereum, finality rule, publish to Anvil and read back | done |
| 9 | 7 | File log, checkpoints, optional witness mode, fork evidence | done |
| 10 | 7 | Escrow recovery check (cipher and format are done in piece 5) | done |
| 11 | 8 | Verifier, onchain checks and auditor mode | done |
| 12 | 8 | `pob` CLI: every command, exit codes, `--json` | done |
| 13 | 8 | Shared test vectors, `pob vectors`, contract differential tests | done |
| 14 | 9 | `js/pob-verify` with vector parity | done |
| 15 | 9 | `js/pob-verify-chain` with viem | done |
| 16 | 10 | `Pob.DemoApp`: passkeys, proof endpoint, virtual authenticator test | done |
| 17 | 11 | Demo scenarios on Anvil, end-to-end tests, performance report | done |
| 18 | 12 | Docs site (docfx, matching l3lint), playground, docs workflow, link and accessibility checks | done |
| 19 | 13 | Hardening, README and project files, final review, final report | next |

## Done

- Piece 1: .NET 10 solution `ProofOfBacking.slnx` with the six source and six test projects from spec section 9. Shared build settings copied from l3lint (warnings as errors, latest-recommended analyzers, central packages, lock files). CI skeleton in `.github/workflows/ci.yml`. ADR 0001.
- Piece 2: `Pob.Core` primitives. `Amount` (unsigned, 2^62 - 1 cap, strict decimal strings, no wrap), `Hex`, `Base64UrlStrict`, `PobException` with stable `ErrorCodes`, RFC 8785 `CanonicalJson` and `EcmaNumber`, `StrictJson`, `TaggedInput` with domain tags, `CryptoPrimitives` (SHA-256, HMAC, HKDF), `Jwk`, `Jwks`, `JwkThumbprint`, `ISigner`, `IKeyStore`, `EcdsaSigner`, `PemFileKeyStore` (mode 600 on Unix), `JwsCompact` and `PobJws`. Known-answer tests: RFC 8785 (section 3.2.2, 3.2.3, Appendix B), RFC 5869 cases 1 to 3, RFC 4231 cases 1 and 2, SHA-256, RFC 7515 A.3, RFC 7638. Property tests: amount overflow, canonical idempotence, number round trip. 169 tests; Pob.Core line coverage 93%.
- Piece 2b: revised spec adopted. `Pob.Core.Compact`: `CompactKeys`, `CompactAttestation`, `CompactStatement`, `CompactSignature` (low-s), `StatementStatus`. Digests tested against values computed in Python; signatures tested against RFC 6979 A.2.5. `Pob.Chain`, `Pob.DemoApp` and `Pob.Chain.Tests` added. 196 tests.
- Piece 3: `Pob.Core.Tree`: `TreeHash`, `MerkleSumTree`, `InclusionVerifier`. Roots and a proof match a separate Python implementation. Property tests: totals, every proof verifies, ledger order, every changed byte fails. `tools/Pob.Benchmarks` and `docs/dev/BENCHMARKS.md`. 240 tests.
- Piece 4: `Pob.Core.Formats` (strict parsers for 13 formats and the ledger file), `Pob.Core.Reconciliation`, `Pob.Core.Reports` (catalog of 38 checks), `spec/schemas`. 383 tests.
- Piece 5: `Pob.Core.Attestations`, `Pob.Core.Escrow` (cipher and plaintext), `Pob.Publisher` (`DayBuilder`, `DayPublisher`, `PublicLayout`), `Pob.BankSim`, `pob publish`. 440 tests.
- Piece 6: Foundry project with pinned dependencies, `MerkleSum`, `BankDirectory`, P-256 helpers. 36 contract tests on Prague (fallback) and Osaka (precompile).
- Piece 7: `PobRegistry`, deploy script, unit, fuzz and invariant tests (79 contract tests), `docs/dev/GAS.md`. Slither has no medium or high findings. All 42 hand-made mutants were caught.
- Piece 8: `Pob.Chain` (Nethereum), `OnchainVerifier`, public file sources, `pob chain` and `pob verify onchain`, tests on Anvil. 486 .NET tests.
- Piece 9: `Pob.Core.Log` (walker, checkpoints, quorum, fork evidence), `Pob.Witness`, `LogVerifier`, `pob verify log`, `pob witness cosign` and `check-evidence`. 521 .NET tests.
- Piece 10: `EscrowVerifier` and `pob escrow open`, with an optional onchain comparison. Escrow size limit. 553 .NET tests.
- Piece 11: `StatementVerifier`, `ProofVerifier`, full statement checks in `LogVerifier`, audit mode, local policy, `pob verify statement`, `pob verify proof`, `pob audit`. 608 .NET tests.
- Piece 12: `pob keys generate`, `pob program init`, `pob bank-sim serve`, `--json`, `--quiet`, `--no-color`. 631 .NET tests.
- Piece 13: 66 vectors in `spec/test-vectors`, `pob vectors`, `OfflineProofVerifier`, contract differential tests on Anvil. 658 .NET tests.
- Piece 14: `js/pob-verify`, equal reports on all 66 vectors, shared `primitives.json`. 661 .NET tests, 132 TypeScript tests.
- Piece 15: `js/pob-verify-chain`, `verifyOnchain`, 17 onchain vectors (83 in all). 663 .NET tests, 159 TypeScript tests.
- Piece 16: `Pob.DemoApp` with passkeys, `js/demo-app`, browser tests with a virtual authenticator. 678 .NET tests, 159 TypeScript tests.
- Piece 17: `pob demo run` with seven scenarios on Anvil, `demo/` scripts, performance report. 691 .NET tests, 159 TypeScript tests.
- Piece 18: docs site with docfx, `tools/Pob.DocsGen`, playground, site checks, `docs.yml`, LICENSE, CHANGELOG, CONTRIBUTING, SECURITY.

## Open decisions

- None. Every conflict listed in ADR 0004 is settled.

## ADRs

- 0001: Keep employer names out of the repository.
- 0002: Strict JWS and JWK profile.
- 0003: RFC 8785 number serialization check.
- 0004: Adopt the revised spec with the onchain module.
- 0005: Compact message details.
- 0006: Merkle sum tree details.
- 0007: Format details.
- 0008: Status rules and the check catalog.
- 0009: Publishing and the bank simulator.
- 0010: Bank directory and the Foundry project.
- 0011: Registry details.
- 0012: Chain client.
- 0013: File log and witness details.
- 0014: Escrow recovery.
- 0015: Verifier details.
- 0016: Command line details.
- 0017: Shared test vectors.
- 0018: TypeScript verifier.
- 0019: TypeScript chain reader.
- 0020: Demo app and passkeys.
- 0021: Demo scenarios.
- 0022: Documentation site.
