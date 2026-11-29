# 0015. Verifier details

- Status: accepted
- Date: 2026-11-28

## Context

Section 10 gives `pob verify statement` only the statement and two key sets. Section 5 also needs the declared FBO accounts and the bank id, which are in `program.public.json`. The spec leaves open which checks apply to past days, how a customer proof finds its statement, what "file log and witness quorum" means for a proof, how a local policy is applied, and what a leaf file is.

## Decision

- A statement is always checked against the program description. `pob verify statement` finds the description and keys next to the statement in the public layout. `--program-public`, `--fintech-jwks` and `--bank-jwks` name others, as files or web addresses. If one is missing, the command stops. It never skips the check.
- `--bank-jwks` works on every verify command and on `pob audit`. The bank's own address is authoritative, so it is the safe choice. The fintech's mirror is the default.
- The order is JWS, format, compact signature, program, attestations one by one, attestations as a set, math, status, time. An attestation that fails stops the attestation and math checks, because the cash is then unknown. Checks that did not run are not listed. Details of per-day checks start with the statement number, so a log report says which day failed.
- Coverage and the item limit are reported only when the math holds.
- A local policy can only be stricter. Each rule uses the stricter value. The result is `policy.local`, which is present whenever a local policy was given. FAIL and WARN there count like the signed ones.
- A cutoff in the future is reported as `statement.staleness` WARN.
- `pob verify log` runs the integrity checks on every statement. Coverage, the item limit and timeliness are reported for the newest one only, as in `pob verify onchain`. Otherwise one bad day would fail a program forever.
- Staleness is not part of `pob verify log`, which has the posting gap rule, or of audits, which look at past days.
- A proof names a statement id. The log is searched from the newest entry back, and stops at the first cutoff before the proof's.
- With a chain, the statement of a proof must equal the onchain one, and the registered program must match. When the registry has not reached that position, the result is `pending_onchain` and the file log checks run as well, because nothing onchain protects the statement yet.
- Without a chain, the log is walked from the statement to the newest checkpoint, and the witnesses are counted.
- The default quorum is 1 when there are witnesses and 0 when there are none, for logs and proofs. This replaces the default of 0 in ADR 0013, which did not follow section 6. `--quorum 0` skips the check. When neither a chain nor a witness was checked, the command says so.
- A balance and the bank name are shown only when the report is not INVALID.
- `pob audit` takes an escrow bundle. "Leaf file" in section 9 is removed, because no format defines one and the bundle already holds every leaf. The audit prints each reconciling item, so the auditor can ask for evidence. It prints no customers and writes no files.
- `pob escrow open` still checks only what recovery needs. A statement with a bad bank attestation does not stop customers from being identified.
- All verifier classes take `now`. None of them reads a clock.

## Consequences

- The TypeScript `verifyStatement` needs the program description as an input too. Section 10 is updated.
- Reports from different verifiers can be compared only if they run the checks in this order and use the same details.
