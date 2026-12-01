# Reconciliation and statuses

On real days the bank and the sub-ledger differ a little: a deposit is credited today and settles tomorrow. PoB allows such items only if they are listed in the signed statement, each with a category, an amount and a direction.

| Number | How it is computed |
| --- | --- |
| Liabilities | The tree's total |
| Attested cash | The sum of the bank's signed balances |
| Adjusted cash | Attested cash plus items that add, minus items that subtract |
| Coverage | Adjusted cash divided by liabilities, in basis points |
| Item size | All items added together, divided by liabilities |

Everything is integer math and rounds down. Verifiers recompute every number.

| Status | When |
| --- | --- |
| FAIL | Coverage is below the floor, 99.90 percent by default |
| WARN | Coverage is below 100 percent, or the items are above their limit, 0.50 percent by default. Also a late, stale or skipped day |
| PASS | None of these |

The amount rules are signed into the statement, and the contract computes them again. Verifiers add the time rules. A verifier can use a stricter policy of its own, never a looser one.

A program that stops posting gets WARN after one missed business day and FAIL after three.
