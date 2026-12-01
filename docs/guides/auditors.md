# For auditors: run checks and auditor mode

## From public files

Check every statement, link and checkpoint:

```powershell
pob verify log --program acme-pay-checking --public-dir https://fintech.example --bank-jwks https://bank.example/.well-known/pob/jwks.json
```

Compare the files with the chain:

```powershell
pob verify onchain --program acme-pay-checking --public-dir https://fintech.example --rpc $env:RPC_URL --registry $env:REGISTRY
```

Use your own limits with `--warn-floor-bps` and `--max-reconciling-bps`. They apply only when they are stricter. Add `--json` for a report you can keep.

Always pass `--bank-jwks` with the bank's own address. The fintech's copy is only a mirror.

## Auditor mode

With an escrow bundle and the key that opens it:

```powershell
pob audit --escrow 4.escrow.json --key escrow.private.pem --public-dir public
```

It checks that every customer appears once, rebuilds the tree, recomputes every total, and verifies every attestation and number of the statement. It lists each reconciling item, so that you can ask for evidence. It prints no customers and writes no files.

## What to ask beyond PoB

- Evidence for each reconciling item. PoB shows that it was disclosed, not that it is true.
- Whether the money at the bank is pledged.
- How the bank protects its key.
- How many customers check. See [detection odds](../security/detection.md).
