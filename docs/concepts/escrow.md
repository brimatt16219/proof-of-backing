# Ledger escrow

In the Synapse failure, the customer records were with the company that failed. PoB puts a copy where it can be recovered.

Every day the publisher encrypts the whole ledger to the escrow agent's public key. The hash of the encrypted file is in the signed statement, so the file cannot be swapped later. Only the agent can open it.

If the fintech fails, the agent runs `pob escrow open`. It decrypts the file, rebuilds the whole tree from the balances and the day's secret, and compares the root with the published one. A matching root proves that this is the ledger customers verified their balances against. The balances are written to a file only if every check passes.

Recovery asks who owns what. It does not say that the cash is there: a day with a shortfall can be recovered too.

Auditors use the same file. `pob audit` also checks every attestation and number of the statement, and lists the reconciling items to ask evidence for.
