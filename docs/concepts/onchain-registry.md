# The onchain registry

A proof is worth something only if everyone sees the same statement. Otherwise a fintech could show each customer a different tree that happens to include them.

The `PobRegistry` contract is the shared log. For each program it accepts one statement after another. It checks the fintech's signature and every bank signature with the P-256 precompile, recomputes the coverage and the status, and stores the root. Nothing can be changed or removed. The contract has no owner and cannot be upgraded.

A program is created once, with signatures of the fintech and the bank. So nobody can claim a bank's name or use its signatures without its consent. A statement is bound to one program, one position and one day.

## Why the chain replaces witnesses

Witnesses are independent parties that co-sign the newest checkpoint of the file log, and refuse when they see two versions. They work without a chain. But a fintech that keeps two groups of witnesses apart could show each group its own log. On a chain there is only one history to show.

The file log stays, for offline checks. Witnesses are optional.

## Finality

A block can still be replaced for a short time. Until the chain says a block is final, a report says `pending_onchain`. That does not change the status.

## What is onchain

Roots, totals and statuses, the same as in the public statement. No customer data, ever.
