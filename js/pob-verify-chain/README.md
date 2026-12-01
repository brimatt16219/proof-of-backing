# pob-verify-chain

Reads Proof of Backing statements from the registry with [viem](https://viem.sh), for `pob-verify`. It only reads. It contacts only the endpoint you pass in.

```ts
import { verifyInclusion, verifyOnchain } from "pob-verify";
import { ChainRegistry } from "pob-verify-chain";

const registry = await ChainRegistry.open({ rpcUrl, registry: address });
const report = await verifyInclusion({ ...input, registry });
const history = await verifyOnchain({ programId, read, registry, fromSeq: 0, now: new Date() });
```

- A statement that is not final yet is reported as `pending_onchain` in `chain.finality`. The status does not change.
- `registry.events` lists the announced statements. Public endpoints may limit the block range.
- `registry.verifyInclusion` asks the contract to fold a proof.
- Anyone who controls the endpoint controls the answers. Use one you trust, or your own node.

The registry is on local Anvil chains and Base Sepolia only.

## Develop

```
npm ci --ignore-scripts
npm run check
npm run coverage
npm run build
```

Build `../pob-verify` first. The tests need Foundry.
