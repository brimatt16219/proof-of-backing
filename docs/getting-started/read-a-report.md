# Read a report

Every verifier gives the same kind of report: a list of checks and one status.

| Status | Meaning |
| --- | --- |
| PASS | Everything holds |
| WARN | Included, with notes. For example large timing items, a late statement or an old one |
| FAIL | Customers are owed more than the bank holds, or the program stopped posting |
| INVALID | A signature, a format or another integrity check failed. Trust nothing in it |

INVALID is the worst. A balance is never shown with it.

```text
Program: acme-pay-checking
As of:   2026-01-16T23:59:59-05:00
PASS     statement.signature
PASS     attestation.signature
PASS     reconcile.math
FAIL     reconcile.coverage: Coverage is 9950 basis points. The shortfall is 24934199.
Coverage: 9950 bps
Status:  FAIL
```

Coverage is in basis points: 10000 is 100 percent. Amounts are in minor units, so 24934199 is $249,341.99.

A check that did not run is not listed. For example, when a bank signature fails, the cash is unknown, so there is no coverage.

Scripts can use `--json`, which prints one JSON object with the report and the exit code. See the [check catalog](../reference/checks.md) and the [exit codes](../reference/exit-codes.md).
