# Demo page

The browser page of `Pob.DemoApp`: passkey sign-in and the customer's own check with `pob-verify`.

```
npm ci --ignore-scripts
npm run check
npm run build
```

Build `../pob-verify` and `../pob-verify-chain` first. `npm run build` writes `src/Pob.DemoApp/wwwroot/app.js`, which is committed. `npm run check-bundle` fails when it is out of date.

## Run the app

```
dotnet run --project src/Pob.DemoApp -- enroll --config demo-app.json --customer-ref cus_000001
dotnet run --project src/Pob.DemoApp -- serve --config demo-app.json --port 5080
```

`demo-app.json` next to the publisher's output folders:

```json
{
  "program_id": "acme-pay-checking",
  "public_dir": "public",
  "proofs_dir": "proofs",
  "customers_file": "customers.json",
  "rpc_url": "http://127.0.0.1:8545",
  "registry": "0x0000000000000000000000000000000000000000"
}
```

`rpc_url` and `registry` can both be left out. Open the printed address, enter the enrollment code and create a passkey.
