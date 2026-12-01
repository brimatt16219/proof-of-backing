# Shared test vectors

Every implementation must give the same result for every case here. The .NET and TypeScript verifiers run them all. The .NET tests also post them to a local Anvil chain and compare the contract's decision.

**The private keys in `keys/` are public on purpose. Never use them for anything else.** All names, balances and accounts are invented.

## Commands

```
pob vectors check --dir spec/test-vectors
pob vectors generate --out <new folder>
```

`generate` uses the keys in `<new folder>/keys` if they exist. ECDSA signatures and escrow encryption are random, so a new run gives other signatures, statement ids and entry hashes. Everything else stays the same.

`primitives.json` lists JSON texts, timestamps, amounts and base64url that every implementation must read or refuse alike.

## Case folders

The first word of a name is the report status: `valid` (PASS), `warn`, `fail` or `invalid`.

| File | Content |
| --- | --- |
| `case.json` | `kind`, `chain`, `now`, `customer_ref`, `quorum`, `min_tree_size` and `daily_secret` |
| `ledger.csv` | The ledger, only when the statement is honest |
| `program.public.json`, `fintech.jwks.json`, `bank.jwks.json` | The program description and keys |
| `statement.jws`, `proof.json`, `checkpoint.jws`, `cosignatures/` | The signed inputs |
| `escrow.json` | The escrow bundle of an honest day |
| `public/` | The whole public folder, for log and onchain cases |
| `registry.json` | What a registry returns, for onchain cases |
| `expected.json` | Every deterministic value of an honest day |
| `expected-report.json` | The verification report |

`kind` says what to verify:

| Kind | Meaning |
| --- | --- |
| `statement` | The statement alone, as in `verifyStatement` |
| `inclusion` | Proof, statement, checkpoint and co-signatures, as in `verifyInclusion`. The trusted witnesses are the listed ones |
| `log` | The public folder from position 0, as in `verifyLog` |
| `onchain` | The public folder and the registry from position 0, as in `verifyOnchain` |

`chain` is the registry's decision when the statement is posted as the first one: `accept`, `reject` or `not_applicable`. The last one means that the statement cannot be opened, or that only a part the contract never sees is wrong.

## Comparing reports

Replace `verifier` in your report with `pob-test-vectors`. Then compare the canonical JSON (RFC 8785) of both reports byte for byte, details included.
