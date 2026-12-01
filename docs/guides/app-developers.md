# For app developers: verify in the app

## Embed the verifier

`pob-verify` has no dependencies and runs in browsers and Node. It makes no network calls and reads no clock. You pass in every file and the time.

```ts
import { checkInclusion } from "pob-verify";

const { report, proof, bankName } = await checkInclusion({
  proof: proofBytes,
  customerRef,
  statementJws, checkpointJws, cosignatures, witnessJwks, quorum: 1,
  program: programBytes, fintechJwks, bankJwks,
  now: new Date(),
});
if (report.status !== "INVALID") {
  show(proof.balance, bankName, report);
}
```

- `customerRef` comes from your app, never from the proof.
- Fetch the bank's keys from the bank's own address.
- Never show a balance when the status is INVALID.

## Read roots from the chain

```ts
import { ChainRegistry } from "pob-verify-chain";

const registry = await ChainRegistry.open({ rpcUrl, registry: address });
```

Pass `registry` to `checkInclusion`. Whoever controls the endpoint controls the answers, so use one you trust.

## Deliver proofs after a passkey sign-in

The route is `GET /pob/v1/me/proof?as_of=latest`. Take the customer from the session and never from the request. The sample app `Pob.DemoApp` shows one way:

- A one-time enrollment code links a passkey to a customer.
- Passkeys need user verification and use P-256.
- A challenge works once, for five minutes.
- The session cookie is HttpOnly and SameSite=Strict.

A page that the fintech serves can lie about what it checked. Tell customers about other verifiers, such as the [playground](../playground/index.md) or `pob verify proof`.

## What to tell the customer

| Status | Message |
| --- | --- |
| PASS | "Verified: your balance is included and fully backed at Example Bank as of Nov 25." |
| WARN | "Included, with notes: see today's reconciliation details." |
| FAIL | "Not fully backed as of Nov 25: shortfall of $X. See details." |
| INVALID | "Could not verify today's proof." |
