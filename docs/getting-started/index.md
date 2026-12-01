# Quickstart

You need the .NET 10 SDK. To post to a local chain you also need [Foundry](https://getfoundry.sh).

## Install the tool from a local build

```powershell
dotnet publish src/Pob.Cli -c Release -o artifacts/pob
```

The program is `artifacts/pob/pob`. Put that folder on your `PATH`, or write the full path in the commands below. Nothing is downloaded from a package feed, because nothing is published yet.

## Run the healthy demo

Start a local chain in one terminal:

```powershell
anvil
```

Run the demo in another:

```powershell
pob demo run --scenario healthy --days 5 --out demo-out
```

It invents a fintech, a bank, a witness, an escrow agent and 50,000 customers. Every day is published, posted and checked. The last line says whether the result was as expected. Without Foundry, add `--no-chain`.

## Verify something yourself

Check the whole file log:

```powershell
pob verify log --program acme-pay-checking --public-dir demo-out/public
```

The demo's days are in January 2026, so you will see FAIL for `log.posting_gap`: the program has not posted since then. That is the rule working. Everything else passes.

Audit the last day with the escrow agent's demo key:

```powershell
pob audit --escrow demo-out/private/escrow/acme-pay-checking/4.escrow.json --key demo-out/private/escrow.private.pem --public-dir demo-out/public
```

Next: [read a report](read-a-report.md).
