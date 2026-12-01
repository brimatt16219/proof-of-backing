# For escrow agents: hold and recover

Create a key, keep the private part offline, and give the fintech the public part:

```powershell
pob keys generate --name escrow --use escrow --out keys
```

Collect a bundle every day. Compare its hash with the one in the public statement now and then, by opening it in a safe place.

If the fintech fails:

```powershell
pob escrow open --bundle 19.escrow.json --key keys/escrow.private.pem --public-dir public --out restored --rpc $env:RPC_URL --registry $env:REGISTRY
```

`restored/ledger.csv` has every customer reference and balance, and `restored/report.json` says what was checked. Both are written only when everything matches. The chain options are optional. Without them you rely on the public files you were given, so keep your own copies of them.
