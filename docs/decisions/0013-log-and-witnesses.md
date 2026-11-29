# 0013. File log and witness details

- Status: accepted
- Date: 2026-11-28

## Context

Section 6 describes the log and witnesses, but leaves open what a witness remembers, what it does after a fork, how co-signatures are counted, and which statement checks belong to the log.

## Decision

- Witnesses and verifiers share one log walker. For each position it checks the entry, its link and cutoff, the statement's signature, format and id, the statement's own log fields and previous digest, and the checkpoint.
- A witness keeps every checkpoint it co-signed, not only the last one. Section 6 asks it to notice if it ever sees two for one position. The state format is `pob.witness-state` and it is private.
- Before signing, a witness compares the newest checkpoint and the published checkpoint at each remembered position with what it signed.
- Evidence needs two checkpoints that the fintech signed. An unsigned or foreign file proves nothing and is ignored.
- Evidence is saved before the fork is remembered, and the state before the co-signature is returned. A crash can lose neither.
- After a fork the witness signs nothing more for that program. An operator must decide what to do.
- A log that went backwards is refused. That alone is not evidence, because an old host copy looks the same.
- A witness signs only for programs that list it with its key.
- The state file is locked while in use, so two runs cannot sign different views.
- A quorum counts distinct keys of known witnesses over exactly the newest checkpoint. Two names for one key count once. A verifier may use its own witness list. Listed witnesses are chosen by the fintech, so an own list is stronger.
- `pob verify log` takes `--program`, and `--quorum` with a default of 0 (changed by ADR 0015). `pob witness cosign` takes `--program`, `--out` and `--evidence-out`. `pob witness check-evidence` is new.
- The newest checkpoint defines the end of the log. Entries after it are not part of the log yet.

## Consequences

- A fintech that shows different logs to two witnesses is caught when either witness sees the other's checkpoint. With a quorum of one per group it is not caught. The onchain registry does not have this limit.
- The full statement checks, such as attestations and reconciliation, are added to `pob verify log` with the statement verifier in piece 11.
