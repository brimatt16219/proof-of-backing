# Proof of Backing

Proof of Backing (PoB) is an open protocol and reference implementation. It lets every customer of a fintech app check, every day, that the money the app shows is included in the published total and held at the partner bank. The bank signs its balances, the fintech commits to every customer balance, a smart contract checks both, and each customer verifies their own balance without seeing anyone else's.

## Why

When the Synapse middleware failed in 2024, partner banks could check their own totals but not which dollars belonged to which customer. About $85 million of customer money could not be located, and accounts were frozen for months. A signed daily proof would have shown the gap on the first day. See the [sources in the specification](reference/spec.md#16-sources).

## One day

![One day: the bank signs its balance, the fintech signs a statement over all customer balances, the contract and the witness check it, the customer verifies, and the escrow agent gets an encrypted copy.](images/daily-cycle.svg)

1. At the cutoff the bank signs one balance for each pooled account.
2. The fintech puts every customer balance into a Merkle sum tree and signs a statement with the root, the total and the bank's signatures.
3. The contract checks the signatures and the coverage, and stores the root for good.
4. Each customer gets a private proof for their own balance and verifies it on their own device.
5. The escrow agent gets an encrypted copy of the ledger, so that balances can be restored if the fintech fails.

## Where to start

| If you want to | Read |
| --- | --- |
| Run the healthy demo in five minutes | [Getting started](getting-started/index.md) |
| See a hole found on its first day | [The Synapse-style replay](demo/index.md) |
| Verify a proof in your browser | [Playground](playground/index.md) |
| Understand how it works | [Concepts](concepts/index.md) |
| Build it into your system | [Guides](guides/index.md) |
| Know what it does not catch | [Security](security/index.md) |
| Read every detail | [Protocol specification](reference/spec.md) |

## Status

This is version 0.1. Contracts run on local Anvil chains and on the Base Sepolia testnet only. There is no mainnet deployment, no real money and no real bank. There is no live testnet registry yet; the demo page will link to it once there is one.
