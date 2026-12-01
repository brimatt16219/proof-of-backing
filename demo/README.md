# Demo scenarios

Everything here is invented. The keys follow from the seed, so anyone can compute them. Never use them for anything else.

```
bash demo/run-demo.sh synapse-drift
```

```
demo/run-demo.ps1 -Scenario synapse-drift
```

Both start a local Anvil chain (Foundry), run the scenario and stop the chain. The output goes to `demo/out/<scenario>`, which must not exist.

| Scenario | What happens | Result |
| --- | --- | --- |
| `healthy` | 30 normal days | PASS every day |
| `synapse-drift` | From day 10 customers are credited with money that never reached the bank | FAIL on day 10 with the exact shortfall, and a growing gap after it |
| `omission` | One customer is left out | That customer's check fails |
| `split-view` | Two statements for one day | The witness writes fork evidence, the contract refuses the second one, and verifiers report INVALID |
| `reconciling-abuse` | Missing cash is called a timing difference | WARN on the first day over the limit |
| `stale` | The bank signs the wrong date | INVALID, and refused onchain |
| `escrow-recovery` | The fintech disappears after day 20 | The trustee restores every balance |

`pob demo run` checks its own result. It exits with 0 when the result is as expected and with 3 when it is not.

| Output | Content |
| --- | --- |
| `summary.json`, `summary.md` | The days and the expectations. Equal for equal seeds, with or without a chain each |
| `chain.json` | Contract addresses and transactions, different in every run |
| `public/` | The public folder of the program |
| `reports/` | Verification reports, for every day and for the whole record |
| `evidence/` | Fork evidence, for `split-view` |
| `private/` | Escrow bundles, the proofs of three sample customers, the witness state, the escrow agent's demo key and a configuration for `Pob.DemoApp` |

Only three customers' proofs are written, because 50,000 customers on 30 days would be 1.5 million files.
