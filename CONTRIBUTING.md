# Contributing

Thank you for helping. Report security problems privately, as the security policy says, not in an issue.

## Rules

- The specification in `spec/SPEC.md` is the source of truth. If it is silent or wrong, write a decision in `docs/decisions` and change the specification in the same pull request.
- No real personal or financial data, no real account or routing numbers, and no employer or client information. All names and ledgers are invented.
- No keys in the repository, except the test keys in `spec/test-vectors/keys`, which are public on purpose.
- No mainnet. Contracts run on local Anvil chains and Base Sepolia only.
- Protocol cryptography comes from `System.Security.Cryptography`, WebCrypto and the P-256 precompile only.
- Time is always passed in. Nothing sends telemetry. Nothing uses the network unless the user gave an address.
- No skipped tests and no weakened checks. Plain language and short sentences.

## Build and test

You need the .NET 10 SDK, Foundry 1.10.1, Node 22.18 or later, and an installed Chrome, Chromium or Edge.

```text
dotnet build ProofOfBacking.slnx
dotnet test --solution ProofOfBacking.slnx
dotnet format ProofOfBacking.slnx --verify-no-changes
```

In `contracts`:

```text
npm ci --ignore-scripts
forge fmt --check
forge test
```

In `js/pob-verify`, then `js/pob-verify-chain`, then `js/demo-app`:

```text
npm ci --ignore-scripts
npm run check
npm test
npm run build
```

`js/demo-app` has no tests of its own; the end-to-end tests cover it.

## Documentation

```text
node docs/build.mjs
```

The site is written to `docs/_site`. Reference, demo and project pages are generated. `node docs/build.mjs --check` also checks links, accessibility, phone width and the playground.

## Generated files that are committed

| File | Written by |
| --- | --- |
| `src/Pob.Chain/Contracts/*.json` | `node export-artifacts.mjs` in `contracts` |
| `src/Pob.DemoApp/wwwroot/app.js` | `npm run build` in `js/demo-app` |
| `spec/test-vectors/cases` | `pob vectors generate`, then `pob vectors check` |

## License

By contributing you agree that your work is licensed under the Apache License 2.0.
