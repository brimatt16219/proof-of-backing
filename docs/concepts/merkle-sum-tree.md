# The Merkle sum tree

The tree turns every customer balance into one root hash and one total.

1. Each customer becomes a leaf: a hash over a secret daily salt, the customer's account commitment and the balance.
2. Padding leaves fill the tree up to a power of two, at least 1,024. This hides how many customers there are.
3. All leaves are sorted by hash. Because hashes are salted, this is a shuffle.
4. Pairs are joined level by level. A parent hashes both child hashes **and both child sums**, and its sum is their total.

The root is one hash and one sum: what customers are owed together.

## A customer's proof

A proof has the customer's salt and balance, and one neighbor for each level: 20 neighbors for a million customers. The verifier hashes its way up and adds the sums. It must arrive at exactly the published root hash and total.

The fintech cannot drop you, shrink your balance or show you another tree without the root changing. It cannot add negative balances either, because amounts are unsigned. An overdrawn customer gets a leaf of 0, and all overdrafts are disclosed as one number that never counts as cash.

## What a proof reveals

Siblings show sums of parts of the tree, but no customer. Salts change every day, so leaves cannot be linked from day to day. See [what PoB does not catch](../security/limits.md).

## A limit

The proof shows that *your* balance is inside. It cannot show that *everyone's* is. That is why many customers should check. The [detection odds](../security/detection.md) say how many.
