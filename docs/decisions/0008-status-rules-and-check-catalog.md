# 0008. Status rules and the check catalog

- Status: accepted
- Date: 2026-11-28

## Context

- Section 5 mixes amount rules with time rules. A contract cannot apply rules that depend on when a verifier runs or on a business calendar.
- Section 5 gives WARN for a skipped business day. Section 8 says WARN after one and FAIL after three.
- `pending_onchain` in section 6 is not a report status.
- Section 11 says adding liabilities never raises the status. That is false when items are over the limit: more liabilities make the same items a smaller share, so WARN can become PASS.
- Coverage can exceed 2^53 - 1 when liabilities are tiny.

## Decision

- The status in a statement and in the contract comes from amounts and policy only: coverage first, then the item limit.
- Verifiers add the time rules. The report status is the worst of all checks.
- A gap between two log entries is WARN for any missed business day. A program that has stopped posting is WARN after one missed business day and FAIL after three. The second rule applies only when a verifier looks at the latest entry.
- Business days are Monday to Friday, using the calendar date written in `as_of`. Holidays are not known, so a holiday gives WARN.
- `pending_onchain` is a result of the `chain.finality` check. It does not change the status.
- Checks have a kind. An integrity failure gives INVALID. An economic failure gives FAIL. An advisory check only warns. The catalog is fixed in `CheckCatalog`.
- Adding and subtracting items both count toward the limit and do not cancel out.
- `coverage_bps_uncapped` and `reconciling_bps` stop at 2^53 - 1.
- Adjusted cash below zero, or a total above 2^62 - 1, is an integrity failure (`reconcile.math`).
- The monotonic rule is restated: more cash never lowers the status. More liabilities never raise coverage and never turn a FAIL into anything else. Without items they never raise the status.

## Consequences

- .NET, TypeScript and Solidity compute the same signed status.
- A FAIL can never be hidden by growing the ledger.
