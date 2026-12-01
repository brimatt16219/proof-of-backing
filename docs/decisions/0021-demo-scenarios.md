# 0021. Demo scenarios

- Status: accepted
- Date: 2026-11-30

## Context

Section 11 lists the scenarios and asks for seeded, deterministic runs on Anvil with 50,000 customers in under two minutes. It does not say what a day is, which keys are used, how many proofs are written or how a run is judged. ADR 0004 noted that `split-view` is caught in two places.

## Decision

- A day is a business day, from 2026-01-05. A demo of calendar days would warn about nothing, because weekends are not missed days, but would post on Sundays.
- Ledgers, daily secrets, nonces and demo keys follow from `--seed`. `summary.json` is equal for equal runs. Signatures, escrow bundles, addresses and transactions are not, so they are kept out of it.
- Demo keys can be computed by anyone who knows the seed. They are for demos only.
- A scenario uses `DayBuilder` directly, because `DayPublisher` refuses the mistakes that scenarios show, and because it writes every customer's proof. Only three sample customers' proofs are written.
- A local Anvil chain gets a random funded account. Base Sepolia needs the account key of ADR 0012. Any other chain is refused. `--no-chain` posts nothing. Every run deploys its own contracts.
- The witness co-signs every day.
- `split-view` is judged in both places: the witness refuses and writes evidence, the contract refuses the second post with `BadSequence`, and a verifier that is shown the second view reports INVALID through the log and through the chain.
- `stale` and `split-view` go wrong on the last day, because nothing can be posted after a day that the contract refused.
- The detection table gives the chance that at least one of m omitted customers checks, `1 - (1 - p)^m`.
- `pob demo run` compares the run with what the scenario must show, and exits with 3 when something is missing. The tests also check the numbers themselves.
- `demo/scenarios/` from the repository layout is not needed. The scenarios are code, so that they cannot drift from it.

## Consequences

- The docs site can publish `summary.json`, the reports and the public folder of a run.
