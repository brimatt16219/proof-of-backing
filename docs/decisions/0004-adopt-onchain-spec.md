# 0004. Adopt the revised spec with the onchain module

- Status: accepted
- Date: 2026-11-28

## Context

After phase 1 the owner replaced `spec/SPEC.md` with a revised version. It adds an onchain registry, compact P-256 signatures, passkey sign-in, a demo app and a chain-reading TypeScript package. Phases 5 to 13 changed. The primitives from phase 1 did not change, but compact digests were added to that phase.

## Decision

- The revised spec replaces the first one. The duplicate copy of the spec file is removed.
- The text ADR 0002 added to section 4 and the redaction from ADR 0001 are applied again, because the replacement did not have them.
- `Pob.Chain`, `Pob.DemoApp` and `Pob.Chain.Tests` join the solution now. Compact digests and signatures join `Pob.Core` now (ADR 0005).
- The Foundry project from phase 0 is added once Foundry is installed on the build machine, so that it is never committed without being built. It must exist before phase 5.

## Conflicts found in the revised spec

Each one is settled by an ADR in the phase that first needs it. Until then nothing depends on it. The phase 3 rows are settled by ADRs 0007 and 0008, the `registerBank` row by ADR 0010, and the digest row by ADR 0011.

| Spec text | Conflict | Phase |
| --- | --- | --- |
| Section 4, attestation and statement examples | They do not show the `compact` member that section 6 requires, or say where it sits | 3 |
| Section 5 and section 8 | Section 5 gives WARN for a skipped business day. Section 8 says FAIL after three | 3 |
| Section 6, `pending_onchain` | It is not one of the report statuses in section 4 | 3 |
| Section 6, `postStatement` | The contract recomputes the status, but the 36-hour, skipped-day and stale rules in section 5 depend on time and a business calendar | 3 and 5 |
| Section 6, `registerBank` | The key proves it owns itself, but nothing proves it owns the `bankId`, so anyone can claim a name first | 5 |
| Section 6, digests | They do not bind a chain id or contract address, so a post can be replayed on another deployment | 5 |
| Section 10, customer proof API | It is titled "not built", but sections 6, 9 and 13 build it in `Pob.DemoApp` | 10 |
| Section 10, `pob-verify` API | It has no compact or onchain input | 9 |
| Section 11, `split-view` | Witnesses write fork evidence in one place and the contract rejects the post in another | 11 |

## Consequences

- Work continues from phase 2 with no rework of phase 1 code.
- The plan in `docs/dev/PROGRESS.md` follows the new phases.
