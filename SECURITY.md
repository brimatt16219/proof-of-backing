# Security policy

## Report a vulnerability

Please report security problems privately through GitHub security advisories: open the repository's **Security** tab and choose **Report a vulnerability**. Do not open a public issue for a vulnerability.

Say what you found, which part it is in, and the smallest input that shows it. Use invented data only. Never send real customer, account or key data.

## Supported versions

There is no release yet. Fixes go to the main branch.

## In scope

- A verifier that accepts something it must refuse, or two verifiers that disagree on one input.
- A contract that accepts a bad statement, or loses an accepted one.
- A public file, report, log or message that reveals a customer, a balance or a secret.
- A way to get another customer's proof or to sign in as somebody else in the demo app.
- A command that sends a transaction to a chain other than local Anvil and Base Sepolia, or that contacts an address the user did not give.

## Out of scope

- The limits that the documentation lists under "What PoB does not catch".
- The demo keys and the test-vector keys. They are public on purpose.
- The simulated bank, which has no authentication and listens on the local machine only.
