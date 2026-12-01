# Threat model

PoB trusts the bank's signing key to reflect its ledger, SHA-256, P-256, and the app that runs the verifier. It trusts the chain, or at least a quorum of witnesses, to keep one history. The fintech, and any middleware between it and the bank, is **untrusted**.

| Threat | Detected by | When |
| --- | --- | --- |
| Customers are owed more than the bank holds | Coverage against signed bank balances | The first statement after the gap appears |
| A customer is left out or shrunk | That customer's proof | When that customer checks |
| Fake negative accounts | Unsigned amounts | Always |
| Different statements for different people | The registry, or the log with witnesses | At the next check |
| A past day is rewritten | The hash chain and the registry | At the next check |
| Forged bank figures | The bank's signature, with the bank's own keys | Every verification |
| A hole called a timing difference | Disclosed and limited items | WARN on the same day |
| Escrow that differs from the published data | The rebuilt root | When escrow is opened |
| An old statement kept on display | The freshness rules | When it is verified |

Continue with [onchain threats](onchain.md), [what PoB does not catch](limits.md) and [detection odds](detection.md).
