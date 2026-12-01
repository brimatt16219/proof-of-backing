# pob-verify

Verifies Proof of Backing statements, customer proofs and logs in browsers and in Node 22.18 or later. It gives the same reports as the .NET verifier on every shared test vector.

- No runtime dependencies. Cryptography comes from WebCrypto, amounts are `BigInt`.
- No network calls and no clock. You pass in every file and the time.
- Browsers provide WebCrypto on secure pages only (https or localhost).

## Use

```ts
import { verifyInclusion } from "pob-verify";

const report = await verifyInclusion({
  proof, customerRef,
  statementJws, checkpointJws, cosignatures, witnessJwks, quorum: 1,
  program, fintechJwks, bankJwks,
  now: new Date(),
});
console.log(report.status, report.checks);
```

`verifyStatement` checks a statement alone. `verifyLog` walks a public folder through a `read` function. `checkInclusion` also returns the statement and the proof; show a balance only when the status is not `INVALID`.

`customerRef` must come from the app, never from the proof. Fetch `bankJwks` from the bank's own address. JSON inputs can be text, bytes or parsed objects. Text and bytes are safer, because a parsed object has already lost duplicate members.

Malformed programs and key sets throw a `PobError`. Everything else is reported.

## Develop

```
npm ci --ignore-scripts
npm run check
npm test
npm run coverage
npm run build
npm run bench
```
