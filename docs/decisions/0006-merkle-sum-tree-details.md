# 0006. Merkle sum tree details

- Status: accepted
- Date: 2026-11-28

## Context

Spec section 3 leaves some tree details open: where padding indexes start, what an empty ledger gives, whether `as_of` is hashed as text or as an instant, the largest tree, and how a verifier treats a `tree_size` that is not a power of two.

## Decision

- Padding leaves are indexed from 0 within the padding, so the first padding leaf has index 0.
- An empty ledger gives a tree of padding leaves only, with a root sum of 0.
- A tree of size 1 is allowed when `min_tree_size` is 1. Its proof has an empty path.
- `lp(as_of)` uses the exact text from the statement. Two spellings of one instant give different salts.
- A balance is between -(2^62 - 1) and 2^62 - 1. An empty `customer_ref` is an error. Totals past the limit are errors.
- `min_tree_size` is from 1 to 2^24, and a tree holds at most 2^24 leaves.
- A verifier rejects a `tree_size` that is not a power of two with `proof.path_length`.
- Check order is account, lengths, path length, leaf index, then folding and the root. The first failure is reported.

The codes are `proof.account`, `proof.path_length`, `proof.leaf_index`, `proof.overflow` and `proof.root_match`.

## Consequences

- The TypeScript verifier and the contract must use the same rules and the same order.
- The 2^24 limit covers about 16.7 million customers per program. Raising it needs no format change.
- A performance tool lives in `tools/Pob.Benchmarks`. CI fails when a target in section 11 is missed.
