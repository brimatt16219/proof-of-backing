# For banks: attestations, keys and the directory

## What to serve

| Route | Returns |
| --- | --- |
| `GET /.well-known/pob/jwks.json` | Your current and recently retired signing keys |
| `GET /pob/v1/programs/{program_id}/attestations?as_of=<timestamp>` | One signed attestation for each FBO account of the program |

An attestation has the account's opaque label, the cutoff, the currency, the ledger balance, a nonce and two signatures. The formats are in the [JSON Schemas](../reference/schemas.md), and the exact bytes are in [section 6 of the specification](../reference/spec.md).

- Sign the balance at exactly the requested cutoff. A wrong date makes the day INVALID.
- Use P-256 with SHA-256. The compact signature must have a low `s`.
- Keep the key in an HSM. Authenticate the fintech, for example with mutual TLS. Both are outside this version.
- Keep retired keys in the JWKS, so that old days can still be verified.

Try it with the simulated bank, which serves both routes on your machine:

```powershell
pob bank-sim serve --state bank-state.json --port 5000
```

## Register onchain

```powershell
pob chain register-bank --rpc $env:RPC_URL --registry $env:REGISTRY --bank-key bank.private.pem --jwks-url https://bank.example/.well-known/pob/jwks.json
```

Your onchain id is the hash of your first key, so nobody else can claim it.

## Approve a program

Read the fintech's public description first: the accounts, the policy and the poster. Then sign your approval:

```powershell
pob chain approve-program --rpc $env:RPC_URL --registry $env:REGISTRY --public-dir https://fintech.example --program acme-pay-checking --poster $env:POSTER --bank-key bank.private.pem --out approval.json
```

Without it the fintech cannot use your attestations onchain.
