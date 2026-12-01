# FAQ

## Is this proof of reserves?

It is similar, with one difference that matters: the other side of the balance is signed by a regulated bank, and compared every day with everything customers are owed.

## Can anyone see my balance?

No. Public files hold one root hash and one total. Your proof goes only to you, after you sign in.

## Do I need to trust the fintech?

Not for the numbers. You need to trust the bank's signature and the program that verifies. Use a verifier that the fintech does not control if you doubt it.

## Do I need crypto?

No. The chain is only a public notebook that cannot be edited. Customers need no wallet and no tokens. Everything except the shared view also works from files.

## Why not zero-knowledge proofs?

They would hide the remaining coarse totals. They are on the [roadmap](roadmap.md). Today's version uses only hashing and P-256, which banks and browsers already have.

## Can I use it in production?

Not yet. Version 0.1 is a reference implementation with a simulated bank. It runs on local chains and a testnet only.

## Does it make a program compliant?

No. PoB produces evidence. It is not legal advice or an audit opinion.
