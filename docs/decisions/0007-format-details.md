# 0007. Format details

- Status: accepted
- Date: 2026-11-28

## Context

Section 4, 6 and 7 formats leave gaps, and two of them cannot be built as written:

- The statement holds `bundle_hash`, which covers the escrow bundle. The bundle holds `statement_id`, which covers the statement. Neither can be computed first.
- The compact digest needs the previous statement digest, but no JSON field carries it. The examples do not show the `compact` member at all.

## Decision

- Escrow manifests and bundles carry `statement_digest`, the compact digest, instead of `statement_id`. The compact digest covers the program, sequence, cutoff, root and totals, and it does not depend on the escrow.
- `compact` is a member of the attestation and statement payloads. The statement's `log` gains `prev_statement_digest`.
- `reconciling.json` is an object with `v`, `typ` (`pob.reconciling-items`), `program_id`, `as_of` and `items`, so a file cannot be used on the wrong day.
- `program.public.json` has `typ` `pob.program-public` and lists the bank id, the declared FBO accounts, the witnesses with their keys, and the policy. `program.json` may list `witnesses`.
- Fork evidence has `typ` `pob.fork-evidence`, the witness id, both checkpoints and the detection time.
- Ids are 1 to 64 letters, digits, dots, underscores or hyphens, starting with a letter or digit. They are safe in file paths and URLs.
- Names are 1 to 200 characters and notes up to 500, without control characters.
- JSON integers are plain digits, at most 2^53 - 1. `tree_size` is a power of two.
- `issued_at` and `published_at` are not before `as_of`.
- A `customer_ref` is 1 to 128 UTF-16 units, without control characters, commas, pipes or double quotes. The ledger file has no quoting and no byte order mark. "-0" is rejected.
- A report may have null `program_id`, `as_of`, `statement_id` and `coverage_bps_uncapped` when they could not be read.
- A JSON Schema describes structure. Parsers also check what a schema cannot, such as real dates, the 2^62 - 1 limit, unique keys and base64url form.
- `reconciling_bps` in the section 4 statement example was 4. The formula gives 0, so the example is corrected.

## Consequences

- The statement can be built in order: attestations, tree, compact digest, escrow bundle, statement, log entry, proofs.
- Tests change every member of a sample of every format and require the schema and the parser to agree.
