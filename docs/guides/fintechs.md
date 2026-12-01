# For fintechs: publish and post daily

## Set up once

```powershell
pob keys generate --name fintech --out keys
```

```powershell
pob program init --id acme-pay-checking --out program.json
```

`program.notes.md` next to it explains every field. Get the bank's keys from the bank's own address, and the escrow agent's public key from the agent.

## Every day

Freeze the ledger at the cutoff and write it as CSV with the columns `customer_ref` and `balance`, in minor units. Then:

```powershell
pob publish --program program.json --ledger ledger.csv --as-of 2026-01-15T23:59:59-05:00 --attestations https://bank.example --public-out public --proofs-out proofs --escrow-out escrow
```

| Output | Where it goes |
| --- | --- |
| `public` | Any static web host. It holds no customer data |
| `proofs` | Private. Give each customer only their own file, after they sign in |
| `escrow` | Private. Send each bundle to the escrow agent |

Existing files are never overwritten. Exit code 1 is WARN and 2 is FAIL, so a job can alert you. A shortfall is published like any other day; hiding it is what PoB makes impossible.

List timing differences with `--reconciling`. Every item is public.

## Post onchain

Register once, after the bank has approved the program:

```powershell
pob chain register-program --rpc $env:RPC_URL --registry $env:REGISTRY --program program.json --bank-approval approval.json
```

Post every day:

```powershell
pob chain post --statement public/programs/acme-pay-checking/statements/0.jws --fintech-jwks public/programs/acme-pay-checking/keys/fintech.jwks.json --bank-jwks public/programs/acme-pay-checking/keys/bank.jwks.json --rpc $env:RPC_URL --registry $env:REGISTRY
```

The account key comes from `POB_CHAIN_KEY` or a file. Only a local Anvil chain and Base Sepolia are accepted.
