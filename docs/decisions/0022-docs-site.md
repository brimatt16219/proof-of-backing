# 0022. Documentation site

- Status: accepted
- Date: 2026-11-30

## Context

Section 9 asks for a site with the same generator and theme as the owner's other project, for generated reference and demo pages, for a playground, and for link and accessibility checks.

## Decision

- docfx 2.81.0 with the `default` and `modern` templates, as in that project, as a local tool. A small template folder adds contrast and accessibility fixes.
- `node docs/build.mjs` builds everything. `tools/Pob.DocsGen` generates the command line, check, exit code, schema, vector, contract, demo and project pages, and a table of decisions. They are not committed, so they cannot go stale.
- The contract reference is read from the NatSpec comments in the sources, so the site can be built without Foundry.
- Demo pages come from `pob demo run` with 2,000 customers. Only public folders, reports and evidence are published. The private folder is not, except one invented customer's proof for the playground.
- With `--rpc` the scenarios post to a local Anvil chain. The workflow does this. Testnet links appear when the owner adds `demo/testnet.json` with `{ "<scenario>": { "transactions": { "<seq>": "<address>" } } }`.
- The playground is bundled from `pob-verify` and `pob-verify-chain`. It uploads nothing and makes requests only to load the sample, or to a chain endpoint the user enters.
- `js/docs/check-site.mjs` serves the built site under its base path and checks every internal link and heading, that external links use https, every page with axe-core 4.14.1 (WCAG 2.2 A and AA and best practices in light, contrast in dark), the width on a phone of 360 pixels, and the playground. External links are not fetched, so that a build does not depend on other sites.
- Any finding fails the check, not only serious ones.
- The workflow runs on every push to main and on pull requests, and publishes from main only. Enabling Pages is an owner task.
- The site's address is taken from the repository's remote. The owner changes it in `docs/docfx.json` if the repository moves.

## Consequences

- axe-core finds only part of all accessibility problems. A person should still try the site with a keyboard and a screen reader.
