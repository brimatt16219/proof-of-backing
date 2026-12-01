# 0020. Demo app and passkeys

- Status: accepted
- Date: 2026-11-30

## Context

Section 10 calls the customer proof API "not built", but sections 6, 9 and 13 build it in `Pob.DemoApp`. The spec does not say who may register a passkey for a customer, how sessions work, or how the browser test runs.

## Decision

- The proof API is built in `Pob.DemoApp` as a sample. Section 10 is updated.
- A passkey is registered with a one-time enrollment code of 128 random bits. `Pob.DemoApp enroll` prints it, and only its hash is stored. A real fintech would hand it over inside its own signed-in app. Without a code, anyone could claim any customer.
- Passkeys are discoverable, need user verification, use ES256 only, and no attestation is asked for. Authenticators store a random user id and no customer reference. The sign-in challenge lists no passkeys, so it does not tell who is a customer.
- Sessions are random 256-bit tokens in server memory, in an HttpOnly and SameSite=Strict cookie. A token is new after every sign-in. A challenge lives five minutes and is used once, also when it fails. A customer stays signed in for 15 minutes.
- The proof route takes the customer from the session only. A request cannot name another one.
- The app listens on localhost only, where browsers allow passkeys without https. It refuses other host names, posts from other origins and large bodies. A strict content policy allows only its own scripts and connections to itself, the chain endpoint and the bank.
- The page verifies with `pob-verify` and `pob-verify-chain`. The program id comes from the app's configuration, not from the proof. A balance is shown only when nothing is INVALID. With a chain no witness is needed. Without one, a listed witness is needed, and if there is neither, the page says so.
- The page shows the customer's reference, so a customer who was given another one can notice.
- The page is bundled with esbuild into `src/Pob.DemoApp/wwwroot/app.js`, and the bundle is committed, like the contract artifacts. Building .NET needs no Node. CI checks that it is current.
- The browser test drives an installed Chrome, Chromium or Edge through the DevTools protocol, with a virtual authenticator and a temporary profile. No browser or test package is downloaded. Without a browser the tests fail; they are not skipped. The test sets the browser's clock.
- Versions: Fido2 4.3.3 (5.0 is a preview), SimpleWebAuthn browser 14.0.0, esbuild 0.28.2. Fido2 brings NSec and libsodium. Only the demo app uses them, and protocol cryptography does not.

## Consequences

- The fintech serves the page, so a dishonest fintech could serve a page that lies. A customer who does not trust it uses another verifier, such as `pob verify proof` or the docs playground. The documentation must say this.
- Restarting the app signs everyone out.
