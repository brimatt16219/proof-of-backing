# From bank HSM to passkey

Everything is signed with one curve, P-256. Bank hardware modules support it, .NET and browsers have it built in, passkeys use it, and contracts can check it.

| Who | Signs | Checked by |
| --- | --- | --- |
| Bank | One attestation for each account and day | Verifiers and the contract |
| Fintech | The statement, the checkpoint and the registration | Verifiers and the contract |
| Witness | A co-signature of a checkpoint | Verifiers |
| Customer | A sign-in challenge, with a passkey | The fintech's app |

Bank and fintech signatures exist twice. One is a JWS over JSON, for people and programs. The other is a compact signature over a fixed binary layout, for contracts. Verifiers check both, and that both say the same.

A bank publishes its keys at its own address. Verifiers should use that address, not the fintech's copy. The onchain directory holds the same key, and only the key's owner can register or rotate it.

A passkey proves to the app that you are you, so that only you get your proof. It does not sign anything about money.
