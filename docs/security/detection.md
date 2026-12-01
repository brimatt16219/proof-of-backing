# Detection odds

A fintech that leaves customers out is caught when one of them checks. If each customer checks a given day with probability *p*, and *m* customers are left out, the chance that at least one notices is:

> 1 - (1 - p)^m

| Left out | 1% check | 5% check | 20% check |
| --- | --- | --- | --- |
| 1 | 1.0% | 5.0% | 20.0% |
| 10 | 9.6% | 40.1% | 89.3% |
| 100 | 63.4% | 99.4% | almost certain |
| 1,000 | almost certain | almost certain | almost certain |

The same holds for *k* random checkers among many customers, when a share *f* is left out: they all miss it with probability (1 - f)^k. With 1 percent left out, 300 random checkers miss it in about 1 of 20 cases.

This assumes that checking is independent, and that the fintech cannot guess who checks. A fintech can guess that a dormant account will not. So:

- Let the app check automatically for everyone, every day.
- Ask for random samples from dormant accounts.
- Use [auditor mode](../guides/auditors.md), which sees every leaf.

The `omission` scenario in the [demo](../demo/omission.md) shows one such customer.
