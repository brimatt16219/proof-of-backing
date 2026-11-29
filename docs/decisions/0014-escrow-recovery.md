# 0014. Escrow recovery

- Status: accepted
- Date: 2026-11-28

## Context

Section 7 says that `pob escrow open` rebuilds the root and compares it with the statement's root. It does not say how the statement is found, what happens on a failed check, or how large a bundle may be. Phase 7 also asks that the recovered root matches the onchain root.

## Decision

- A bundle has a cutoff but no sequence number. The log is read from the newest checkpoint back until an entry has exactly the bundle's cutoff text. Cutoffs rise, so the search stops at the first earlier one.
- The statement is trusted only after its log entry, checkpoint, JWS and compact signature verify. The compact signature must be from the key that signed the JWS.
- The bundle hash, recipient and statement digest must match the statement, and the manifest must match the bundle header.
- Each customer appears once, and each account commitment is recomputed.
- The totals must match the manifest and the statement. The rebuilt tree must have the statement's root hash, sum and size. The statement's tree size is used, because the minimum tree size is not public.
- The report uses the existing check ids. Details never hold a customer or a balance.
- The ledger is written only when every check passes. A ledger that does not match what was published is not a safe base for payouts. A trustee who must inspect a failed bundle can use the library.
- `ledger.csv` uses the ledger input format, so it can be read by the same tools. Existing files are never overwritten.
- `--rpc` and `--registry` are optional and go together. With them, `chain.statement_match` must pass. A statement that is not final yet is shown as pending and does not block recovery.
- A shortfall in the statement does not block recovery. Recovery asks who owns what, not whether the cash is there.
- A plaintext is at most 120,000,000 bytes, because the bundle is one JSON string and the platform's JSON writer stops near 125,000,000. One million customers with 45-character references fit. `pob publish` refuses a larger ledger before it writes anything.

## Consequences

- Without the chain, a trustee relies on the public files given. A fintech that shows different logs to different people is only caught by the chain or by witnesses (ADR 0013).
- The earlier log is not walked. `pob verify log` does that.
- Larger programs need a streamed bundle format in a later version.
