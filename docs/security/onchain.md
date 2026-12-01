# Onchain threats

| Threat | Mitigation |
| --- | --- |
| A contract bug accepts a bad statement | Small, immutable contracts. Unit, fuzz and invariant tests, static analysis, and a comparison with the .NET verifier on every test vector |
| The fintech registers a fake bank key | A key must sign its own registration. Verifiers compare it with the bank's published keys |
| The fintech stops posting | A missing day is public. WARN after one business day, FAIL after three |
| A block is replaced, or posts are censored | The finality rule. The file log and witnesses work without the chain |
| A signature is replayed or altered | Digests bind the program, the position and the day. Registration binds the chain and the contract |
| Customer data reaches the chain | Only roots, totals and statuses are posted |
| The chain endpoint lies | Use one you trust, or your own node |

The contracts run on local Anvil chains and Base Sepolia only. The commands refuse every other chain before they use a key.
