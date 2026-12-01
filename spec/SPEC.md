# Proof of Backing: Build Spec

Nov 26, 2026 · @brian

> **How to use this doc.** Export it to Markdown and save it as `spec/SPEC.md` in an empty repository. Then open Claude Code in that repository and paste the prompt from the "Build prompt for Claude Code" section. This spec is the single source of truth for the build.

## 1. Overview

**Proof of Backing (PoB)** is an open protocol and reference implementation that lets every customer of a fintech app verify, every day, that the money the app shows them is actually held at the app's partner bank.

### The problem

Most fintech apps do not hold deposits themselves. A partner bank holds customer money in pooled "for benefit of" (FBO) accounts, while the fintech or a middleware company keeps the sub-ledger that says how much of the pool belongs to each customer. When that sub-ledger and the bank's records drift apart, nobody notices until it is too late.

That is what happened when the Synapse middleware failed in 2024. Partner banks could check their own totals but had no independent way to check which dollars belonged to which customer. About $85 million of customer money could not be located, accounts were frozen for months, and reconciliation was still incomplete in January 2026. The FDIC proposed a rule in September 2024 requiring daily reconciliation and bank-held beneficial-owner records, but as of September 2026 it was still only a proposal.

### What PoB does

1. **The bank signs** its end-of-day balance for each FBO account.
2. **The fintech commits** to every customer balance in a Merkle sum tree and publishes the root and total, signed.
3. **A smart contract verifies** the bank's signature and the coverage math onchain and records the day's root in a public, append-only registry, so every customer sees the same statement.
4. **Each customer verifies** that their own balance is inside the commitment, after signing in with a passkey, without seeing anyone else's.
5. **A signed, encrypted copy** of the customer-level ledger goes into escrow every day, so balances can be restored within days if the fintech fails.

### Goals

- A precise, versioned protocol spec (v0.1) with canonical encodings and test vectors.
- A .NET 10 reference implementation: core library, publisher CLI, verifier CLI, bank simulator, statement log, and escrow export.
- **An onchain module:** Solidity contracts (built and tested with Foundry) that verify bank-signed P-256 attestations through the EIP-7951 precompile, check coverage, and record each day's statement root. The chain is the shared log, which replaces independent witnesses.
- **Passkey sign-in** for the customer proof API (WebAuthn), using the same P-256 curve as the bank attestations.
- A zero-dependency TypeScript verifier that apps can embed, producing identical results to the .NET verifier on the shared test vectors, and able to read statement roots from the chain.
- An end-to-end demo that replays a Synapse-style failure and shows PoB flagging the gap on day one, onchain.

### Non-goals (v0.1)

- No real bank, core banking or BaaS integrations. The bank side is a simulator plus a documented API a real bank could implement.
- **No mainnet deployment and no real funds.** Contracts run on a local Anvil chain and the Base Sepolia testnet only.
- No tokens, no custody of crypto assets, no stablecoin issuance. The chain is used only as a public verifier and log.
- No zero-knowledge proofs. Range and completeness guarantees rely on auditor mode and customer checks; zk proofs are a later version.
- No production key management. Keys sit behind an interface; the reference uses local PEM files.
- No claim of legal or regulatory compliance. PoB produces evidence; it is not legal advice or an audit opinion.
- No card network, merchant acquiring or payment processing features.

### Users

| Role | What they do with PoB |
| --- | --- |
| Partner bank | Signs daily FBO balance attestations; holds the escrowed ledger |
| Fintech (program manager) | Builds the daily statement and per-customer proofs; publishes them |
| Customer | Taps "Verify my balance" in the app; the embedded verifier checks their proof |
| Verifier or auditor | Runs the verifier daily on public statements; in auditor mode, checks the full leaf set |
| Witness | Co-signs each statement-log checkpoint so the fintech cannot show different roots to different people |
| Escrow agent or trustee | Holds encrypted ledger bundles; restores balances after a failure |

### Success criteria for v0.1

- A customer can verify their balance and the statement offline, from files, with either verifier, in under one second for a 1 million-customer tree.
- The Synapse-style demo shows FAIL on the first day the sub-ledger and bank diverge, with the exact shortfall.
- All shared test vectors pass identically in .NET and TypeScript.
- No customer identifier or balance other than the customer's own appears in any public artifact.

## 2. How it works

&#91;embedded content: daily cycle · 6 parties, one signed statement per program per day\]

One **program** is one fintech's set of customer balances at one partner bank (one or more FBO accounts). Each business day, for each program:

1. **Cutoff.** At the program's end-of-day cutoff time `T` (an RFC 3339 timestamp with offset), the fintech freezes its sub-ledger snapshot and the bank freezes its FBO ledger balances.
2. **Bank attestation.** The bank signs one attestation per FBO account with its P-256 key (a JWS for offchain use plus a compact signature for the contract) and serves it at its attestation endpoint. Its public keys are published as a JWKS and registered in the onchain registry.
3. **Tree.** The publisher builds a Merkle sum tree over every customer's positive balance at `T` (section 3). Overdrawn customers are reported separately as an aggregate receivable, never as negative leaves.
4. **Reconciliation.** The publisher compares the tree total with the sum of bank-attested balances, applies only disclosed reconciling items, and computes a status (section 5).
5. **Statement.** The publisher signs a daily statement holding the root, total, attestations, reconciliation and status (section 4) and appends it to the program's statement log (section 6).
6. **Onchain posting.** The publisher submits the statement's compact fields and the bank's compact signatures to the `PobRegistry` contract, which verifies the bank signatures with the P-256 precompile, recomputes coverage and emits a `StatementPosted` event (section 6).
7. **Proofs.** The publisher emits one inclusion proof per customer. The app delivers each proof only to its owner, after a passkey sign-in.
8. **Escrow.** The publisher exports the full customer-level ledger, encrypts it to the escrow agent's key, signs it, and delivers it (section 7).
9. **Checks.** Verifiers recompute coverage from files or straight from the chain. Customers verify their own proofs against the onchain root whenever they open the app.

Every artifact is a plain file (JSON or JWS text), so the whole cycle runs offline and can be replayed from disk.

## 3. Cryptography and the Merkle sum tree

All rules here are normative for protocol version `pob/0.1`. Both verifiers must implement them byte for byte.

### Primitives

| Purpose | Choice | Notes |
| --- | --- | --- |
| Hash | SHA-256, full 32-byte output | Never truncated |
| MAC for salts | HMAC-SHA-256 | Keyed by the program's daily secret |
| Signatures | ES256 (ECDSA P-256 with SHA-256) as JWS compact serialization (RFC 7515) | Built into .NET and WebCrypto; no third-party crypto |
| Public keys | JWKS (RFC 7517); `kid` is the RFC 7638 thumbprint | Banks and fintechs publish JWKS documents |
| Canonical JSON | JSON Canonicalization Scheme (RFC 8785) | Every signed or hashed JSON object is canonicalized first |
| Escrow encryption | ECDH P-256 key agreement, HKDF-SHA-256, AES-256-GCM | See section 7 |

Ed25519 is not used because .NET 10 has no built-in Ed25519 type; ES256 keeps both verifiers free of third-party crypto.

### Amounts

- Every amount is a non-negative integer number of minor units (cents for USD), in the range 0 to 2^62 - 1.
- In JSON, amounts are decimal **strings** with no sign, no leading zeros (except "0") and no decimal point, for example `"1250000"`. This avoids floating-point loss in JavaScript.
- In hashed byte strings, amounts are 8-byte unsigned big-endian (`u64be`).
- Any addition that exceeds 2^62 - 1 is an error, never a wrap.
- v0.1 supports one currency per program (ISO 4217 code, `USD` in all examples).

### Domain separation

Every hash input starts with an ASCII tag and a zero byte, so a leaf can never be read as a node or vice versa:

| Tag | Used for |
| --- | --- |
| `pob/0.1/acct` | Account commitment |
| `pob/0.1/salt` | Per-customer daily salt (HMAC input) |
| `pob/0.1/leaf` | Customer leaf |
| `pob/0.1/pad` | Padding leaf |
| `pob/0.1/node` | Inner node |
| `pob/0.1/attest` | Compact attestation digest (section 6) |
| `pob/0.1/stmt` | Compact statement digest (section 6) |
| `pob/0.1/bank` | Onchain bank id (section 6) |
| `pob/0.1/bank-register` | Bank registration digest (section 6) |
| `pob/0.1/bank-rotate` | Bank key rotation digest (section 6) |
| `pob/0.1/program` | Onchain program id (section 6) |
| `pob/0.1/program-register` | Program registration digest (section 6) |

`lp(x)` below means a 4-byte big-endian length followed by the bytes of `x`.

### Leaves

- **Account commitment:** `acct = SHA256("pob/0.1/acct" 0x00 || lp(program_id) || lp(customer_ref))`, where `customer_ref` is the fintech's stable internal account identifier (UTF-8). It never appears in public artifacts; only the customer's own app knows it.
- **Daily salt:** `salt = HMAC-SHA256(daily_secret, "pob/0.1/salt" 0x00 || lp(program_id) || lp(as_of) || acct)`. `daily_secret` is 32 random bytes generated per program per day and kept by the publisher (and escrowed). Because the salt changes daily, leaf hashes cannot be linked across days.
- **Customer leaf:** `hash = SHA256("pob/0.1/leaf" 0x00 || salt || acct || u64be(balance))`, `sum = balance`.
- **Overdrawn accounts:** customers with a negative balance get a leaf with balance 0, so they can still verify they are included. Their negative amounts are summed into the statement's `receivables` field, which never offsets liabilities.
- **Padding leaf:** `hash = SHA256("pob/0.1/pad" 0x00 || HMAC-SHA256(daily_secret, "pob/0.1/pad" 0x00 || u64be(index)))`, `sum = 0`.

### Tree construction

1. Build one leaf per customer account in the snapshot. Each `customer_ref` must appear exactly once.
2. Pad the leaf count up to the configured size tier: the smallest power of two that is at least `max(count, min_tree_size)`, where `min_tree_size` defaults to 1,024. This hides the exact customer count.
3. Sort all leaves (customer and padding) by leaf hash, ascending, byte-wise. Because hashes are salted, this order is a deterministic shuffle.
4. Combine pairs left to right, level by level. **Inner node:** `hash = SHA256("pob/0.1/node" 0x00 || L.hash || u64be(L.sum) || R.hash || u64be(R.sum))`, `sum = L.sum + R.sum`. Committing to both child sums, not only their total, closes the summation attack on the original Maxwell tree described by Hu, Zhang and Guo.
5. The root is the pair `(root_hash, root_sum)`. `root_sum` is the program's total customer liabilities.

Details (ADR 0006): padding indexes start at 0 within the padding. An empty ledger gives a tree of padding leaves with a root sum of 0. `lp(as_of)` uses the exact statement text. Balances are from -(2^62 - 1) to 2^62 - 1, and `customer_ref` is not empty. A tree has at most 2^24 leaves. Verifiers reject a `tree_size` that is not a power of two.

### Inclusion proof verification

Given a proof (section 4) and a statement:

1. Recompute `acct` from the app's own `customer_ref` and check it equals `proof.acct`.
2. Recompute the leaf hash from `proof.salt`, `acct` and `proof.balance`.
3. Check the path length equals `log2(statement.tree_size)` and the leaf index is less than `tree_size`.
4. Fold the path: at each level the sibling sits left or right according to the bit of the leaf index. Check every sibling sum is within range and every addition does not overflow.
5. Check the result equals the statement's `root_hash` and `root_sum`.
6. Verify the statement signature, the bank attestations and the statement's log checkpoint (sections 4 to 6).
7. Show the customer: their balance in the tree, the date, the coverage status and the bank's name.

### Attacks this design avoids

| Known attack on proofs of liabilities | How PoB handles it |
| --- | --- |
| Summation attack on the original Maxwell tree (parent shows only a total) | Inner nodes hash both child sums |
| Negative balances inserted to shrink the total | Amounts are unsigned; overdrafts are 0-leaves plus a separate receivable |
| Weak or truncated hashes | Full SHA-256 only |
| Missing data binding (proofs reused across programs or days) | Program id and date are bound into salts, statements and log entries |
| Two customers mapped to one leaf | `acct` is derived from a unique `customer_ref`; auditor mode checks uniqueness |
| Showing different roots to different customers | Statement log with witness co-signatures (section 6) |
| Shorter fake paths | Path length must equal `log2(tree_size)` |
| Leaking other customers' balances | Daily salts, padding tiers and shuffled order; siblings expose only subtree totals |

Known limit: inclusion proofs only protect customers who actually check, and sibling subtree totals leak some coarse information. Balance splitting and zero-knowledge range proofs (as in DAPOL+ and Summa) are planned for a later version (section 14).

## 4. Data formats

Conventions for every format: UTF-8 JSON; hashes and salts as lowercase hex; amounts as decimal strings (section 3); timestamps as RFC 3339 with an offset; every object carries `"v": "pob/0.1"` and a `typ`. Unknown fields must be rejected by verifiers in v0.1 (strict parsing). Each format gets a JSON Schema (draft 2020-12) in `spec/schemas/`.

JWS and key conventions (ADR 0002): every protected header is the canonical JSON of exactly `alg`, `kid` and `typ`, so its serialized member order is `alg`, `kid`, `typ`. `kid` is the RFC 7638 thumbprint of a key in the relevant JWKS. Signatures are the 64-byte `r || s` form from RFC 7518 section 3.4. All base64url text is unpadded and must be the canonical encoding. JWKs must be EC P-256 with only the members `kty`, `crv`, `x`, `y`, `kid`, `alg` (`ES256`) and `use` (`sig`); a `kid` that is not the key's thumbprint, or a private member `d`, is rejected. Ids are 1 to 64 letters, digits, dots, underscores or hyphens, starting with a letter or digit. JSON integers are plain digits up to 2^53 - 1 (ADR 0007). Strict JSON parsing also rejects duplicate member names, comments, trailing commas, a byte order mark and lone surrogates.

### Program configuration (`program.json`, private to the publisher)

```json
{
  "v": "pob/0.1",
  "typ": "pob.program",
  "program_id": "acme-pay-checking",
  "fintech_id": "acme-pay",
  "fintech_name": "Acme Pay",
  "currency": "USD",
  "cutoff_time_zone": "America/New_York",
  "min_tree_size": 1024,
  "bank": { "bank_id": "example-bank", "jwks": "keys/bank.jwks.json", "fbo_accounts": ["FBO-001"] },
  "signing_key": "keys/fintech.private.pem",
  "escrow_recipient_jwk": "keys/escrow.public.jwk.json",
  "policy": { "warn_floor_bps": 9990, "max_reconciling_bps": 50 }
}
```

### Ledger snapshot input (`ledger.csv`, private)

Header `customer_ref,balance`. `balance` is a signed integer string in minor units (negative means overdrawn). Duplicate `customer_ref` values are a hard error. There is no quoting and no byte order mark. A `customer_ref` is 1 to 128 UTF-16 units without control characters, commas, pipes or double quotes (ADR 0007).

### Reconciling items input (`reconciling.json`, private, may be empty)

Disclosed, categorized differences between bank cash and customer liabilities at cutoff, such as ACH credits received by the bank but not yet posted to customers. Each item: `kind` (one of `pending_ach_credit`, `pending_ach_debit`, `card_settlement_in_transit`, `fee_income_unswept`, `other`), `direction` (`adds_to_cash` or `subtracts_from_cash`), `amount`, `note`. The file is an object with `v`, `typ` (`pob.reconciling-items`), `program_id`, `as_of` and `items`.

### Bank attestation (JWS compact, public)

Protected header: `{"alg":"ES256","typ":"pob-attestation+jws","kid":"<thumbprint>"}`. Payload (canonicalized before signing):

```json
{
  "v": "pob/0.1",
  "typ": "pob.bank-attestation",
  "bank_id": "example-bank",
  "bank_name": "Example Bank, N.A.",
  "program_id": "acme-pay-checking",
  "fbo_account_id": "FBO-001",
  "as_of": "2026-11-25T23:59:59-05:00",
  "currency": "USD",
  "ledger_balance": "2640000000",
  "issued_at": "2026-11-26T01:12:03-05:00",
  "nonce": "9f2c41d08a7b6e35",
  "compact": { "digest": "<64 hex>", "r": "<64 hex>", "s": "<64 hex>" }
}
```

`fbo_account_id` is an opaque label assigned by the bank, never the real account number.

### Daily statement (JWS compact, public)

Protected header: `{"alg":"ES256","typ":"pob-statement+jws","kid":"<thumbprint>"}`. The `statement_id` is the SHA-256 of the canonicalized payload.

```json
{
  "v": "pob/0.1",
  "typ": "pob.statement",
  "program_id": "acme-pay-checking",
  "fintech_id": "acme-pay",
  "fintech_name": "Acme Pay",
  "as_of": "2026-11-25T23:59:59-05:00",
  "currency": "USD",
  "tree": { "root_hash": "<64 hex>", "root_sum": "2639870000", "tree_size": 65536 },
  "attestations": ["<bank attestation JWS>"],
  "reconciliation": {
    "attested_cash": "2640000000",
    "reconciling_items": [ { "kind": "pending_ach_debit", "direction": "subtracts_from_cash", "amount": "95000", "note": "ACH debits settled at bank, posting at 06:00" } ],
    "adjusted_cash": "2639905000",
    "liabilities": "2639870000",
    "receivables": "41200",
    "coverage_bps": 10000,
    "reconciling_bps": 0,
    "status": "PASS",
    "policy": { "warn_floor_bps": 9990, "max_reconciling_bps": 50 }
  },
  "escrow": { "bundle_hash": "<64 hex>", "recipient_kid": "<thumbprint>" },
  "log": { "seq": 412, "prev_entry_hash": "<64 hex>", "prev_statement_digest": "<64 hex>" },
  "published_at": "2026-11-26T02:00:00-05:00",
  "compact": { "digest": "<64 hex>", "r": "<64 hex>", "s": "<64 hex>" }
}
```

`coverage_bps` is `floor(adjusted_cash x 10000 / liabilities)`, capped at 10000 for display; the uncapped value is also stored in the verification report. When liabilities are 0, coverage is 10000.

### Inclusion proof (JSON, private to one customer)

```json
{
  "v": "pob/0.1",
  "typ": "pob.inclusion-proof",
  "program_id": "acme-pay-checking",
  "as_of": "2026-11-25T23:59:59-05:00",
  "statement_id": "<64 hex>",
  "acct": "<64 hex>",
  "salt": "<64 hex>",
  "balance": "125000",
  "leaf_index": 40211,
  "path": [ { "hash": "<64 hex>", "sum": "310000" } ]
}
```

`path` lists siblings from the leaf level up to just below the root. The side of each sibling comes from the bits of `leaf_index` (bit 0 at the leaf level; a 0 bit means the current node is the left child).

### Verification report (JSON, output of either verifier)

```json
{
  "v": "pob/0.1",
  "typ": "pob.verification-report",
  "program_id": "acme-pay-checking",
  "as_of": "2026-11-25T23:59:59-05:00",
  "statement_id": "<64 hex>",
  "checks": [ { "id": "statement.signature", "result": "pass", "detail": "" } ],
  "coverage_bps_uncapped": 10000,
  "status": "PASS",
  "verified_at": "2026-11-26T07:30:00-05:00",
  "verifier": "pob-dotnet/0.1.0"
}
```

`status` is `PASS`, `WARN`, `FAIL` (economics) or `INVALID` (any cryptographic or format check failed). A check result is `pass`, `warn`, `fail` or `pending_onchain` (only for `chain.finality`). Fields that could not be read are null. Check ids form a fixed, documented catalog in `CheckCatalog` (ADR 0008; for example `statement.signature`, `attestation.signature`, `attestation.freshness`, `proof.path_length`, `proof.root_match`, `log.chain`, `log.witness_quorum`, `reconcile.coverage`). Exit codes for CLIs: 0 PASS, 1 WARN, 2 FAIL, 3 INVALID, 64 usage error.

Log entries, checkpoints and escrow bundles are defined in sections 6 and 7.

## 5. Reconciliation rules and statuses

### Inputs and formulas

- `liabilities` = `tree.root_sum` (sum of all positive customer balances).
- `attested_cash` = sum of `ledger_balance` across the statement's bank attestations.
- `adjusted_cash` = `attested_cash` + sum of `adds_to_cash` items - sum of `subtracts_from_cash` items. It may not go below 0.
- `receivables` = sum of the absolute values of overdrawn balances. It is disclosed but **never** counted toward coverage.
- `coverage_bps_uncapped` = `floor(adjusted_cash x 10000 / liabilities)`; 10000 when liabilities are 0.
- `reconciling_bps` = `floor(sum of all item amounts x 10000 / liabilities)`; 0 when liabilities are 0.
- All arithmetic uses integers; division rounds toward zero; verifiers recompute every number and reject a statement whose stored values differ.

### Status rules (evaluated in this order)

| Status | When |
| --- | --- |
| `INVALID` | Any signature, schema, canonicalization, hash or log check fails; an attestation's `as_of`, `program_id` or `currency` does not match the statement; the attested FBO accounts differ from the program's declared set; an attestation key is not in the bank's JWKS |
| `FAIL` | `coverage_bps_uncapped` is below `policy.warn_floor_bps` (default 9990, meaning 99.90%) |
| `WARN` | Coverage is at least the floor but below 10000; or `reconciling_bps` exceeds `policy.max_reconciling_bps` (default 50); or the statement was published more than 36 hours after `as_of`; or the log skipped a business day; or the verifier runs more than 72 hours after `as_of` (stale) |
| `PASS` | None of the above |

Details (ADR 0008): the signed status, which the contract recomputes, uses only the amount rules (coverage and the item limit). Verifiers add the time rules, and the report status is the worst of all checks. Business days are Monday to Friday in the written offset of `as_of`. A gap between log entries is WARN. A program that has stopped posting is WARN after one missed business day and FAIL after three. Adding and subtracting items both count toward the limit. Basis points stop at 2^53 - 1. Negative adjusted cash or an overflow is INVALID.

The policy values are part of the signed statement so verifiers judge each day by the rules the fintech committed to. Verifiers may apply stricter local policy and must say so in the report (`policy.local`, ADR 0015). `pob verify log` checks every statement and reports coverage for the newest one.

### Why reconciling items are limited

Real programs always have timing differences (ACH and card settlement), so a strict "cash equals liabilities" rule would fail every day. Allowing unlimited reconciling items would let a fintech explain away a real hole. PoB allows them only if each one is categorized and disclosed in the signed statement, and flags the day as WARN once they exceed the policy limit. Auditor mode (section 11) can request evidence for each item.

### What the customer sees

| Status | App message (suggested) |
| --- | --- |
| PASS | "Verified: your balance is included and fully backed at Example Bank as of Nov 25." |
| WARN | "Included, with notes: see today's reconciliation details." |
| FAIL | "Not fully backed as of Nov 25: shortfall of $X. See details." |
| INVALID | "Could not verify today's proof." |

## 6. Statement log, onchain registry and passkeys

A proof only means something if everyone sees the same statement. Without a shared log, a fintech could hand each customer a different root that happens to include them. PoB keeps a hash-chained file log (below) for offline use, and makes the **onchain registry** the authoritative public log: once a statement root is accepted by the `PobRegistry` contract, it cannot be changed or shown differently to different people. Witness co-signatures (below) remain as an optional mode for deployments that cannot use a chain.

### Log entry (JSON, public)

```json
{
  "v": "pob/0.1",
  "typ": "pob.log-entry",
  "program_id": "acme-pay-checking",
  "seq": 412,
  "as_of": "2026-11-25T23:59:59-05:00",
  "statement_id": "<64 hex>",
  "prev_entry_hash": "<64 hex>"
}
```

`entry_hash` = SHA-256 of the canonicalized entry. The first entry has `seq` 0 and a `prev_entry_hash` of 64 zeros. `seq` increases by exactly 1 per entry, and `as_of` strictly increases.

### Checkpoint and co-signatures

- **Checkpoint** (JWS signed by the fintech, `typ` `pob-checkpoint+jws`): payload `{v, typ: "pob.checkpoint", program_id, seq, entry_hash, created_at}`.
- **Co-signature** (JWS signed by a witness, `typ` `pob-cosignature+jws`): the same payload plus `witness_id`.
- A witness co-signs only if the new checkpoint extends the chain it last co-signed: it fetches every entry since its last `seq`, recomputes the hashes and checks they link. It stores its last `(seq, entry_hash)` per program.
- If a witness ever sees two different signed checkpoints for the same `seq`, it refuses and writes a **fork evidence** file containing both. Fork evidence is publishable proof of misbehavior.
- Verifiers require a quorum of known witnesses (configured per verifier; default 1 of the program's listed witnesses in v0.1, or none when it lists none, recommended 2 or more in production). A quorum counts distinct witness keys over exactly the newest checkpoint.
- A witness remembers every checkpoint it co-signed. After a fork it co-signs nothing more for that program. Evidence needs two checkpoints signed by the fintech (ADR 0013).

### Public file layout

The entire public side is static files, so it can be hosted on any static host, CDN or object store:

```
/programs/{program_id}/
  program.public.json          # ids, names, currency, witness list, policy
  keys/fintech.jwks.json
  keys/bank.jwks.json          # mirror; the bank's own URL is authoritative
  log/entries/{seq}.json
  statements/{seq}.jws
  checkpoints/{seq}.jws
  checkpoints/latest.jws
  cosignatures/{seq}/{witness_id}.jws
```

Per-customer inclusion proofs are **never** placed here. The fintech delivers each proof only to its owner, through the app's authenticated API.

Publishing rules (ADR 0009): private files go to `{proofs-out}/{program_id}/{seq}/{acct}.json` and `{escrow-out}/{program_id}/{seq}.escrow.json`. Every output must be new, and the log entry is written after all other files of the day, just before `checkpoints/latest.jws`. `program.public.json` never changes. Published keys are added to and never removed. The daily secret is kept only inside the escrow bundle.

### Compact signed messages (for contracts)

Contracts cannot cheaply parse JSON, so every bank attestation and every statement also carries a **compact signature** over a fixed binary layout, in addition to its JWS. Both verifiers check the JWS, the compact signature, and that the compact fields equal the JSON fields.

- `program_key = SHA256(lp(program_id))`, `fbo_key = SHA256(lp(fbo_account_id))`, `as_of_unix` = the cutoff as Unix seconds.
- **Attestation digest:** `SHA256("pob/0.1/attest" 0x00 || program_key || fbo_key || u64be(as_of_unix) || u64be(ledger_balance) || SHA256(nonce))`.
- **Statement digest:** `SHA256("pob/0.1/stmt" 0x00 || program_key || u64be(seq) || u64be(as_of_unix) || root_hash || u64be(root_sum) || u64be(tree_size) || u64be(attested_cash) || u64be(adds_total) || u64be(subtracts_total) || u64be(receivables) || u8(status) || prev_statement_digest)`, where status is 1 PASS, 2 WARN, 3 FAIL.
- Signatures are raw P-256 `(r, s)` over the digest, encoded in JSON as `compact: { "digest": "<hex>", "r": "<hex>", "s": "<hex>" }`. Contracts key everything on digests, never on signature bytes, so ECDSA signature malleability has no effect.
- Details (ADR 0005): the digest is the ECDSA message hash and is not hashed again. Signatures must be low-s (`s <= n/2`); every verifier rejects high-s, as the contract library does. `nonce` is exactly 16 lowercase hex characters and is hashed as UTF-8 text. `as_of` has whole seconds only. The first statement uses 32 zero bytes as `prev_statement_digest`. `program_key` and `fbo_key` are the only hash inputs without a domain tag, apart from `SHA256(nonce)`; their first byte can never match a tag.

### Onchain registry (`PobRegistry` and `BankDirectory`)

Two immutable Solidity contracts, with no owner, no upgrade path, no token and no payable functions:

| Contract and function | What it does |
| --- | --- |
| `BankDirectory.registerBank(bankId, key, jwksUrlHash, sig)` | A bank registers its P-256 public key; `sig` is the key signing its own registration, so nobody else can register a bank's key. `jwksUrlHash` lets verifiers cross-check the key against the bank's published JWKS |
| `BankDirectory.rotateKey(bankId, newKey, sigByOldKey, sigByNewKey)` | Key rotation, signed by the current key and the new key; old keys stay valid for statements already posted |
| `PobRegistry.registerProgram(registration, fintechSig, bankSig)` | Creates a program once from its program key, fintech key, bank id, policy and FBO keys; the caller becomes its poster. Both the fintech and the bank sign. The bank's key must already be in `BankDirectory` |
| `PobRegistry.postStatement(registryId, stmt, attestations, fintechSig)` | Verifies the fintech signature and every bank attestation with the P-256 precompile; checks `seq` is exactly one more than the last, `as_of` increases, `prev_statement_digest` links, every declared FBO account is attested exactly once with the same `as_of`; recomputes attested cash, adjusted cash, coverage basis points and status under the program's policy; rejects the post if any value differs; stores the digest, root and status; emits `StatementPosted(registryId, seq, asOf, rootHash, rootSum, coverageBps, status)` |
| `PobRegistry.latest(registryId)` and `statementAt(registryId, seq)` | Read the latest or any past accepted statement |
| `PobRegistry.verifyInclusion(registryId, seq, leafHash, leafSum, index, path)` | View function that folds a Merkle sum path against the stored root, for apps that prefer an onchain check |

**Bank ids (ADR 0010):** `bankId = SHA256("pob/0.1/bank" 0x00 || x || y)` of the bank's first key, so nobody can claim another bank's id. Registration and rotation digests also cover the chain id and the contract address. A key is used at most once, and only the current key is accepted for new statements.

**Program ids (ADR 0011):** `registryId = SHA256("pob/0.1/program" 0x00 || programKey || fintech x || fintech y || bankId)`. The registration digest covers the chain id, the contract, the poster, the policy and the FBO keys, so statements cannot be replayed elsewhere and nobody can use a bank's attestations without its consent. FBO keys are strictly ascending, and attestations are passed in that order. A cutoff in the future is refused.

**Signature verification:** use the P-256 precompile at address `0x100` through OpenZeppelin Contracts' `P256` library. On Ethereum mainnet the precompile is EIP-7951 (Final, activated in the Fusaka upgrade, 6,900 gas per check; failure returns empty output rather than reverting). Base and other OP Stack chains expose the same interface at the same address. The library's Solidity fallback keeps tests working on chains without the precompile.

**Target chains:** a local Anvil chain for development and tests, and the Base Sepolia testnet for the public demo. Mainnet deployment is out of scope.

**Reorgs:** verifiers treat a statement as final only after the chain's finality signal (finalized block tag on L1, or L1 finality for the L2 batch). Until then the report says `pending_onchain`. In practice a statement is final when the registry returns it at the `finalized` block (ADR 0012).

### Passkey sign-in for the customer proof API

The reference fintech demo app (an ASP.NET Core minimal API plus a small web page) lets customers register and sign in with passkeys (WebAuthn) using Fido2NetLib on the server and SimpleWebAuthn in the browser. After sign-in the page fetches the customer's own inclusion proof, reads the statement root from the chain, and verifies everything in the browser with `pob-verify`. No passwords are stored, and the proof endpoint never serves a proof to anyone but its owner. Passkeys use the same P-256 curve as the bank and fintech keys, which the docs site explains as a single chain of trust from the bank's HSM to the customer's device. Registering a passkey needs a one-time enrollment code (ADR 0020).

## 7. Ledger escrow

In the Synapse collapse the customer-level records were held by the failed middleware, so even banks that were still operating could not say who owned what. PoB's escrow makes the customer-level ledger independently recoverable and provably consistent with what was published.

### Plaintext

UTF-8 text. The first line is a canonical JSON manifest; the remaining lines are pipe-delimited records with no padding (the same conventions as FDIC Part 370's output files):

```
{"v":"pob/0.1","typ":"pob.escrow-manifest","program_id":"acme-pay-checking","as_of":"2026-11-25T23:59:59-05:00","statement_digest":"<64 hex>","daily_secret":"<64 hex>","record_count":51234,"liabilities":"2639870000","receivables":"41200"}
customer_ref|acct|balance
cus_000001|<64 hex>|125000
cus_000002|<64 hex>|-4100
```

`statement_digest` is the compact digest (section 6). The escrow cannot hold `statement_id`, because the statement holds the escrow hash (ADR 0007).

Because the manifest includes the day's `daily_secret`, a trustee can rebuild the exact tree and every inclusion proof.

### Envelope (JSON, given to the escrow agent; its hash is public)

- Generate an ephemeral P-256 key pair; run ECDH with the recipient's public key (a JWK without `alg` and `use`).
- Derive a 32-byte key with HKDF-SHA-256 (random 32-byte salt, info `pob/0.1/escrow`).
- Encrypt with AES-256-GCM (random 12-byte nonce). The additional authenticated data is the canonical JSON of the envelope header (`program_id`, `as_of`, `statement_digest`, `recipient_kid`, `epk`).
- Envelope fields: `v`, `typ` (`pob.escrow-bundle`), the header fields, `hkdf_salt`, `nonce`, `ciphertext` and `tag` (base64url).
- `bundle_hash` = SHA-256 of the canonical envelope. It goes into the signed statement, which binds the escrow to the day's published commitment.

### Recovery check

`pob escrow open` decrypts with the recipient's private key, rebuilds the Merkle sum tree from the records and the `daily_secret`, and confirms the rebuilt root equals the statement's root. A matching root proves the escrowed ledger is the same ledger customers verified against.

The statement is found by the bundle's cutoff, and its log entry, checkpoint, signature and compact signature are checked first. With `--rpc` and `--registry` the statement must also equal the onchain one. The check reads only the signed statement and the records; it never reports customer data. The ledger is written to `ledger.csv`, with the report in `report.json`, only when every check passes (ADR 0014). A plaintext is at most 120,000,000 bytes.

### Regulatory mapping

The FDIC's 2024 proposal (12 CFR Part 375) would require a standardized pipe-delimited beneficial-ownership file defined in its Appendix A. Because that rule was still a proposal as of September 2026, v0.1 keeps its own minimal format behind an `IEscrowFormat` interface, so a Part 375 exporter can be added once a final rule fixes the fields (section 14).

## 8. Threat model

**Trust assumptions:** the partner bank's signing key reflects its real ledger (the bank is a regulated, examined entity); at least a quorum of witnesses is honest; customers' apps run an untampered verifier; SHA-256 and P-256 are secure. The fintech (and any middleware between it and the bank) is **untrusted**.

### What PoB catches

| Threat | Detected by | When |
| --- | --- | --- |
| Sub-ledger total exceeds money at the bank (the Synapse failure) | Coverage check against signed bank balances | The first statement after the gap appears |
| A customer's balance left out or understated | That customer's inclusion proof | When that customer checks |
| Fake negative or offsetting accounts | Unsigned amounts; overdrafts disclosed separately | Always (construction rule) |
| Different roots shown to different customers | Statement log, witness co-signatures, fork evidence | At the next checkpoint |
| Rewriting or deleting a past day | Hash chain and witness state | At the next checkpoint |
| Forged bank figures | Bank signature checked against the bank's own JWKS URL | Every verification |
| Hiding a hole with vague "timing differences" | Disclosed, categorized, capped reconciling items | WARN on the same day |
| Escrow that does not match published data | Recovery check rebuilds the root | Whenever escrow is opened (and in daily self-tests) |
| Stale statements kept on display | Freshness check | At verify time |

### What PoB does not catch (stated plainly in the docs)

- **A dishonest or compromised bank key.** PoB moves trust from the fintech to the bank; it does not remove it. Mitigation: banks keep keys in HSMs and publish rotation and revocation in their JWKS.
- **Customers who never check.** Omission is only caught for customers who verify. The docs must show the detection-probability math (the chance that k random checkers miss an omitted fraction of accounts) so programs can set expectations.
- **Money that is pledged or encumbered at the bank.** A ledger balance shows money is recorded, not that it is unencumbered. Out of scope for v0.1.
- **Collusion between the fintech and a witness quorum.** Mitigation: diverse, independent witnesses and a quorum of 2 or more in production.
- **Information leakage from sibling subtree totals.** Coarse only; balance splitting and zero-knowledge proofs are future work.
- **Intraday problems.** PoB is end-of-day. A shortfall that appears and is repaired within one day is not visible.

### Onchain-specific threats

| Threat | Mitigation |
| --- | --- |
| Contract bug accepts a bad statement | Contracts are small and immutable; Foundry unit, fuzz and invariant tests; differential tests against the .NET verifier on every vector; Slither static analysis in CI |
| Fintech registers a fake bank key | Bank keys come only from `BankDirectory`, where a key must sign its own registration; verifiers also check the key against the bank's JWKS URL |
| Fintech simply stops posting | A missing day is itself public evidence; verifiers report WARN after one missed business day and FAIL after three |
| Chain reorganization or censorship | Finality rule in section 6; the file log and optional witnesses keep working if the chain is unavailable |
| Signature malleability or replay across programs | Contracts key on digests that bind program, sequence and date; `seq` must increase by exactly one |
| Leaking customer data onchain | Only roots, totals and statuses are posted, the same as the public statement; no customer data ever goes onchain |

### Data protection rules

- No customer identifier, name, account number or balance other than the requesting customer's own appears in any public file.
- `customer_ref` stays private; only salted hashes of the account commitment ever leave the publisher.
- The publisher never logs balances or `customer_ref` values at Info level or above.
- Keys are loaded through an `ISigner` / `IKeyStore` abstraction; the reference implementation reads PEM files and refuses world-readable private key files on Unix.

## 9. Architecture, tech stack and repo layout

### Stack

| Area | Choice |
| --- | --- |
| Core, CLI, simulators | .NET 10 (LTS), C# (latest), nullable enabled, warnings as errors |
| Crypto | `System.Security.Cryptography` only (SHA-256, HMAC, ECDsa P-256, ECDiffieHellman, HKDF, AesGcm) |
| CLI parsing | System.CommandLine |
| Bank simulator and demo app | ASP.NET Core minimal APIs |
| Smart contracts | Solidity (current stable 0.8.x), Foundry (forge, anvil, cast), OpenZeppelin Contracts 5.x (`P256`), Slither in CI |
| Chain access from .NET | Nethereum (posting statements, reading events) |
| Chain access from TypeScript | viem, in a separate `pob-verify-chain` package so the core verifier stays dependency-free |
| Passkeys | Fido2NetLib (server) and SimpleWebAuthn (browser) |
| .NET tests | xUnit plus FsCheck property tests |
| Embeddable verifier | TypeScript (strict), ES modules, zero runtime dependencies, WebCrypto and BigInt only; runs in browsers and Node 22.18+ |
| JS tests | `node:test` |
| Docs site | Same generator, theme and layout as l3lint's docs site; if that repository is not available locally, Astro Starlight |
| Hosting | GitHub Pages, deployed by GitHub Actions (`actions/deploy-pages`) |
| License | Apache-2.0 |

### Components

| Project | Responsibility |
| --- | --- |
| `Pob.Core` | Amounts, canonical JSON (RFC 8785), domain-separated hashing, Merkle sum tree, proofs, JWS and JWKS, compact digests, data models, reconciliation math, log hashing, escrow crypto |
| `Pob.Publisher` | Reads program config, ledger CSV and reconciling items; fetches or loads attestations; builds tree, statement, proofs, log entry, checkpoint and escrow; writes the public file layout |
| `Pob.Chain` | Posts statements to `PobRegistry`, registers programs and banks, reads `StatementPosted` events, applies the finality rule |
| `Pob.Verifier` | Verifies statements, proofs, logs, witness quorums and onchain state; auditor mode over an escrow bundle; emits verification reports |
| `Pob.Witness` | Optional witness mode: keeps per-program witness state, co-signs checkpoints, writes fork evidence |
| `Pob.Cli` | The `pob` .NET global tool wrapping all of the above |
| `Pob.BankSim` | Simulated partner bank: holds FBO balances, signs attestations (JWS and compact), serves JWKS, registers in `BankDirectory`, supports fault injection |
| `Pob.DemoApp` | Sample fintech app: passkey sign-in, per-customer proof endpoint, browser verification page |
| `contracts/` | `BankDirectory.sol`, `PobRegistry.sol`, `MerkleSum.sol`, Foundry tests and deploy scripts |
| `js/pob-verify` | Customer-side verifier for apps and the docs playground; identical results to `Pob.Verifier` on all test vectors |
| `js/pob-verify-chain` | Reads statement roots and events from the chain with viem and feeds them to `pob-verify` |
| `docs/` | Documentation website with an in-browser verification playground |

### Repository layout

```
proof-of-backing/
  spec/
    SPEC.md                    # this document
    schemas/                   # JSON Schemas for every format
    test-vectors/              # shared vectors used by .NET, TS and Solidity tests
  src/
    Pob.Core/  Pob.Publisher/  Pob.Chain/  Pob.Verifier/
    Pob.Witness/  Pob.Cli/  Pob.BankSim/  Pob.DemoApp/
  tests/
    Pob.Core.Tests/  Pob.Publisher.Tests/  Pob.Chain.Tests/
    Pob.Verifier.Tests/  Pob.Witness.Tests/  Pob.Cli.Tests/
    Pob.EndToEnd.Tests/
  contracts/
    src/  test/  script/  foundry.toml
  js/
    pob-verify/  pob-verify-chain/  demo-app/
  demo/
    run-demo.ps1  run-demo.sh  # run a scenario of pob demo run on a local Anvil chain
  docs/                        # documentation website source
  .github/workflows/
    ci.yml                     # .NET, Foundry, Slither, TS, vector parity
    docs.yml                   # build site and deploy to GitHub Pages
    release.yml                # pack artifacts; publishing stays manual
  Directory.Build.props  Directory.Packages.props  global.json
  README.md  CONTRIBUTING.md  SECURITY.md  LICENSE  NOTICE  CHANGELOG.md
  CLAUDE.md                    # conventions for future agent sessions
```

### Documentation website (GitHub Pages)

Published at `https://<owner>.github.io/proof-of-backing/` from the `docs/` folder by `docs.yml` on every push to `main` (with the correct base path). Required sections and pages:

| Section | Pages |
| --- | --- |
| Home | What PoB is in one paragraph, the Synapse story in three sentences, the daily-cycle diagram, links to quickstart, playground and the live testnet registry |
| Getting started | Install the `pob` tool from a local build; run the healthy demo on a local Anvil chain in five minutes; read a verification report |
| Concepts | Programs and FBO accounts; the Merkle sum tree; reconciliation and statuses; the onchain registry and why the chain replaces witnesses; P-256 from bank HSM to passkey; ledger escrow |
| Guides | For fintechs: publish and post daily. For banks: implement the attestation endpoint, JWKS and directory registration. For app developers: embed `pob-verify`, add passkey sign-in, read roots from the chain. For auditors: run checks and auditor mode |
| Reference | Protocol spec (from `spec/SPEC.md`), JSON Schemas, contract API and events (generated from NatSpec), CLI reference generated from `pob --help`, check catalog, exit codes, test vectors |
| Playground | Load a statement and inclusion proof (or fetch the root from the testnet); verify fully in the browser; nothing is uploaded |
| Demo | The Synapse-style replay: a day-by-day table of coverage and status, with links to that day's artifacts and its testnet transaction |
| Security | Threat model, onchain threats, what PoB does not catch, detection-probability math, how to report a vulnerability |
| Project | FAQ, roadmap, changelog, license, contributing |

The docs build must generate the demo artifacts and the CLI reference from the code, so the site can never drift from the implementation. Generated pages are not committed (ADR 0022). It must meet WCAG 2.2 AA (headings, contrast, keyboard use, labelled form fields in the playground) and work at phone width.

## 10. CLI and HTTP API reference

### `pob` commands

| Command | What it does |
| --- | --- |
| `pob keys generate --name <n> --out <dir> [--use signing\|escrow]` | Creates a P-256 key pair: private PEM (mode 600) and public JWKS with an RFC 7638 `kid`, or a plain JWK for an escrow agent |
| `pob program init --id <id> --out program.json` | Writes a program config template and a notes file that explains it (ADR 0016) |
| `pob publish --program <file> --ledger <csv> --as-of <rfc3339> --attestations <dir or url> --public-out <dir> --proofs-out <dir> --escrow-out <dir> [--reconciling <file>]` | Runs the full daily cycle for one program and day; refuses to overwrite an existing `seq` |
| `pob chain deploy --rpc <url> [--key <file>]` | Deploys `BankDirectory` and `PobRegistry` (local Anvil or Base Sepolia only; refuses known mainnet chain ids) |
| `pob chain register-bank --rpc <url> --registry <addr> --bank-key <pem> --jwks-url <url> [--key <file>]` | Registers a bank's first key |
| `pob chain approve-program --rpc <url> --registry <addr> --public-dir <dir or url> --program <id> --poster <addr> --bank-key <pem> --out <file> [--bank-id <hex>]` | Run by the bank: signs its agreement to a program (ADR 0012) |
| `pob chain register-program --rpc <url> --registry <addr> --program <file> --bank-approval <file> [--key <file>]` | Run by the fintech: creates the program onchain |
| `pob chain post --statement <file> --fintech-jwks <file> --bank-jwks <file> --rpc <url> --registry <addr> [--key <file>]` | Posts a statement and its attestations; waits for inclusion and reports the transaction |
| `pob verify statement --statement <file or url> [--program-public ...] [--fintech-jwks ...] [--bank-jwks ...]` | Checks signatures, compact digests, the program, attestations, reconciliation math and status |
| `pob verify proof --proof <file> --customer-ref <ref> --public-dir <dir or url> [--rpc <url> --registry <addr>] [--quorum <n>]` | Full customer check: proof, statement, and the onchain root (or the file log and witness quorum when no RPC is given) |
| `pob verify onchain --program <id> --public-dir <dir or url> --rpc <url> --registry <addr> [--from-seq <n>]` | Reads every posted statement, checks it matches the published files, and reports gaps and finality |
| `pob verify log --program <id> --public-dir <dir or url> [--from-seq <n>] [--quorum <n>]` | Walks the file log's hash chain and checks every statement and checkpoint |
| `pob audit --escrow <bundle> --key <pem> --public-dir <dir or url> [--rpc <url> --registry <addr>]` | Auditor mode: decrypts escrow, checks unique accounts, rebuilds the root, recomputes totals, checks the full statement and lists the items to ask evidence for |
| `pob witness cosign --program <id> --public-dir <dir or url> --state <file> --key <pem> --id <witness_id> --out <dir> --evidence-out <dir>` | Optional witness mode (section 6): co-signs or writes fork evidence |
| `pob witness check-evidence --evidence <file> --fintech-jwks <file>` | Checks that fork evidence proves a fork |
| `pob escrow open --bundle <file> --key <pem> --public-dir <dir or url> --out <dir> [--rpc <url> --registry <addr>]` | Decrypts, runs the recovery check and restores the ledger |
| `pob bank-sim serve --state <file> --port <n>` | Starts the simulated bank |
| `pob demo run --scenario <name> --out <dir> [--days <n>] [--customers <n>] [--seed <n>] [--rpc <url>] [--no-chain]` | Generates a full multi-day scenario, posting to a local Anvil chain by default, and checks its result (ADR 0021) |
| `pob vectors generate --out <dir>` and `pob vectors check --dir <dir>` | Creates and checks the shared, deterministic test vectors |

Every `pob verify` command and `pob audit` take `--bank-jwks <file or url>` for the bank's own keys. All but `verify onchain` take `--warn-floor-bps <n>` and `--max-reconciling-bps <n>` for a stricter local policy (ADR 0015).

Global options: `--json` (machine-readable output), `--quiet`, `--no-color`. Exit codes: 0 PASS, 1 WARN, 2 FAIL, 3 INVALID, 64 usage error, 70 internal error. `--json` prints one canonical JSON object with `exit_code`, and with `report` or `error` when there is one (ADR 0016). Every command works fully offline when given files instead of URLs.

### Bank attestation API (what a real bank would implement)

| Method and path | Returns |
| --- | --- |
| `GET /.well-known/pob/jwks.json` | The bank's current and recently retired signing keys |
| `GET /pob/v1/programs/{program_id}/attestations?as_of=<rfc3339>` | `{"attestations": ["<JWS>", ...]}` for every FBO account in the program |

Authentication between fintech and bank (mutual TLS or OAuth 2.0 client credentials) is out of scope for v0.1 but documented in the bank guide. The simulator implements these two routes without authentication plus admin routes for demos (set balance, inject delay, sign a wrong date).

### Customer proof API (built in the demo app)

`GET /pob/v1/me/proof?as_of=latest`, authenticated as the customer, returns that customer's inclusion proof. Apps then fetch the public statement, checkpoint and co-signatures from the static layout and verify locally. `Pob.DemoApp` implements it with passkeys and `as_of=latest` or an exact cutoff (ADR 0020).

### `pob-verify` (TypeScript) API

```ts
verifyStatement(input: {
  statementJws: string; program: JsonInput; fintechJwks: JsonInput; bankJwks: JsonInput;
  now: Date | string; localPolicy?: Policy;
}): Promise<VerificationReport>;

verifyInclusion(input: {
  proof: JsonInput; customerRef: string; statementJws: string;
  checkpointJws: string; cosignatures: string[]; witnessJwks: Record<string, JsonInput>;
  quorum: number; program: JsonInput; fintechJwks: JsonInput; bankJwks: JsonInput;
  now: Date | string; localPolicy?: Policy;
}): Promise<VerificationReport>;

verifyLog(input: {
  programId: string; read: (path: string) => Promise<Uint8Array | null>;
  fromSeq: number; quorum: number; now: Date | string; localPolicy?: Policy;
}): Promise<VerificationReport>;
```

`checkpointJws` is the checkpoint of the statement's own log entry, which is rebuilt from the statement. `read` returns a file of the public layout, or null (ADR 0017). `verifyOnchain({ programId, read, registry, fromSeq, now })` compares a public folder with a registry, and `verifyInclusion` takes an optional `registry`. `pob-verify-chain` provides one with `ChainRegistry.open({ rpcUrl, registry })` (ADR 0019). `JsonInput` is text, bytes or a parsed object. A `now` string keeps its offset (ADR 0018).

`now` is always passed in, never read from the clock inside the library, so results are reproducible.

## 11. Testing strategy, test vectors and demo scenarios

### Unit tests against published standards

- RFC 8785 canonicalization examples, including number and Unicode edge cases.
- RFC 5869 HKDF test vectors.
- RFC 7515 Appendix A.3 (ES256 JWS) verification example.
- RFC 7638 JWK thumbprint example.
- SHA-256 and HMAC-SHA-256 known-answer tests.

### Property tests (FsCheck)

- For any list of balances: the root sum equals the total, every customer's proof verifies, and changing any single byte of any proof makes verification fail.
- Sums near 2^62 are rejected rather than wrapped.
- Leaf order is independent of input order (same root for any permutation of the ledger rows).
- Reconciliation status is monotonic: adding cash never lowers the status; adding liabilities never raises coverage, never clears a FAIL, and without items never raises the status (ADR 0008).
- Canonicalize, parse, canonicalize is idempotent.

### Shared test vectors (`spec/test-vectors/`)

A directory of small, readable cases, each a folder with inputs, expected outputs and an `expected-report.json`. Valid cases: 1 customer, 3 customers, a power-of-two count, overdrawn customers, zero liabilities, reconciling items within and over the limit. Invalid cases: bad signature, wrong `kid`, wrong `as_of`, wrong program, tampered sibling hash, tampered sibling sum, shortened path, overflow, non-canonical JSON, unknown field, broken log chain, missing witness quorum.

ECDSA signatures are randomized, so vectors are generated once with fixed keys stored in the vectors folder and then committed. `pob vectors check` recomputes every deterministic value and verifies every signature. Both the .NET and TypeScript test suites must run the full vector set and produce identical reports (CI compares them byte for byte after canonicalization, with `verifier` replaced by `pob-test-vectors`). The layout is in `spec/test-vectors/README.md` (ADR 0017).

### Demo scenarios (`pob demo run`)

| Scenario | What happens | Expected result |
| --- | --- | --- |
| `healthy` | 30 days, 50,000 customers, normal timing items | PASS every day |
| `synapse-drift` | From day 10 the middleware's sub-ledger credits customers for money that never reached the bank | FAIL on day 10 with the exact shortfall; every later day FAIL with a growing gap |
| `omission` | One customer is silently left out | That customer's verification fails; the report includes the detection-probability estimate for a given checker rate |
| `split-view` | Two different statements are produced for the same day | Witnesses refuse and write fork evidence; verifiers report INVALID |
| `reconciling-abuse` | A shortfall is labelled as large "timing" items | WARN on the first day over the limit |
| `stale` | The bank signs the wrong date | INVALID |
| `escrow-recovery` | The fintech disappears after day 20 | The trustee opens day 20's escrow, the root matches, and balances are restored to a CSV |

Days are business days. All scenarios are seeded and deterministic (apart from signature bytes and what covers them), run in under two minutes each, and produce the artifacts the docs site's Demo page publishes.

### Contract tests (Foundry)

- Unit tests for every function and revert path in `BankDirectory`, `PobRegistry` and `MerkleSum`.
- Fuzz tests: random statements and attestations; any single-field change must make `postStatement` revert.
- Invariant tests: `seq` only increases by one, stored roots never change, and stored status always equals the status recomputed from stored totals.
- Differential tests: every shared test vector is posted to a local Anvil chain and the contract's accept or reject decision must match the .NET verifier's on everything the contract can see (ADR 0017).
- Precompile tests on a chain with the P-256 precompile (Anvil with the Osaka hardfork) and on one without it (fallback path).
- Gas report (`forge test --gas-report`) recorded in the final report; Slither runs in CI with no high-severity findings.
- The demo scenarios post to Anvil, so `synapse-drift` produces an onchain FAIL on day 10 and `split-view` is rejected by the contract.

### Non-functional tests

- 1,000,000-customer tree: build in under 30 seconds and verify one proof in under one second in both verifiers (record the machine in the report).
- Line coverage at least 90% for `Pob.Core` and `Pob.Verifier`, 80% elsewhere.
- The docs site builds in CI, passes a link check, and passes an automated accessibility scan with no serious issues.

## 12. Engineering standards and hard constraints

### Hard constraints (never break these)

1. **No git remote operations and no publishing.** Do not push, tag, create releases, publish to NuGet or npm, or enable GitHub Pages. Write the workflows; the owner runs them. Local commits are allowed only if the owner asks.
2. **No mainnet, no real funds.** Contracts run only on local Anvil and Base Sepolia. `pob chain deploy` must refuse known mainnet chain ids. Never handle real private keys with funds; testnet keys come from environment variables and are never committed.
3. **Employer separation.** Use only public sources. No code, data, product names, internal terms or knowledge from the owner's employer or any financial institution. Sample names are fictional ("Acme Pay", "Example Bank, N.A.").
4. **No real personal or financial data.** All ledgers are generated. No real account numbers, routing numbers, names or SSNs anywhere, including tests and docs.
5. **No third-party crypto in the protocol core.** Only `System.Security.Cryptography` in .NET and WebCrypto in TypeScript. In Solidity, signature checks go through the P-256 precompile via OpenZeppelin's audited `P256` library. No hand-rolled primitives beyond the spec's composition of standard ones.
6. **Offline by default.** No network calls except to URLs and RPC endpoints the user passes explicitly and the local simulators. No telemetry.
7. **Determinism.** Same inputs and keys produce the same trees, proofs, reports and file layouts (signature bytes excepted). Time is always injected (`TimeProvider` in .NET, a `now` argument in TypeScript).
8. **Spec is the source of truth.** If code and spec disagree, fix the code. If the spec is wrong or ambiguous, write the decision in `docs/decisions/` (ADR format) and update the spec text in `spec/SPEC.md` in the same change.
9. **No shortcuts.** No `TODO` stubs in shipped paths, no skipped or ignored tests, no catching and swallowing exceptions, no weakening a check to make a test pass.
10. **Writing style.** No em dashes in any documentation, comments or CLI text. Plain language; short sentences.

### Code standards

- .NET: nullable enabled, `TreatWarningsAsErrors`, analyzers at the recommended level, `dotnet format` clean, central package management, `InvariantGlobalization` where possible, no static mutable state.
- Public APIs in `Pob.Core` and `Pob.Verifier` have XML doc comments; errors use a small set of typed exceptions or result types with stable error codes that match the check catalog.
- Secrets (private keys, `daily_secret`) are held in `byte[]` or `Span<byte>` and zeroed after use where practical; never logged.
- TypeScript: `strict`, no `any`, no runtime dependencies, BigInt for amounts, `crypto.subtle` for SHA-256, HMAC and ECDSA verify.
- CLI output is readable by people by default and stable JSON with `--json`.

### Documentation standards

- README with a 60-second explanation, quickstart, a link to the docs site and the limits from section 8.
- Every concept page states what PoB proves and what it does not.
- `SECURITY.md` with a reporting address placeholder for the owner to fill in.
- `CLAUDE.md` describing build, test and vector commands and the hard constraints, for future agent sessions.

## 13. Build phases and definition of done

Work through the phases in order. Each phase ends with a green `dotnet build`, `dotnet test` and (from phase 8) `npm test`, and an update to `docs/dev/PROGRESS.md`, so an interrupted session can resume from that file.

| Phase | Deliverable | Done when |
| --- | --- | --- |
| 0. Scaffold | Solution, projects, Foundry project, `Directory.*.props`, `global.json`, CI skeleton, `CLAUDE.md`, `docs/dev/PROGRESS.md` | Empty solution and empty Foundry project build; an empty test runs in CI config |
| 1. Primitives | Amounts, canonical JSON, tagged hashing, HMAC, JWS ES256, JWKS and thumbprints, compact digests | All RFC known-answer tests pass |
| 2. Tree | Merkle sum tree, padding tiers, ordering, proof generation and verification | Property tests pass; 1M-leaf benchmark recorded |
| 3. Formats | Models, strict parsing, JSON Schemas, reconciliation math and statuses, check catalog | Schema and reconciliation tests pass |
| 4. Publisher and bank | `Pob.Publisher`, `Pob.BankSim` with fault injection, `pob publish` | One-day publish produces the full public and private layout, including compact signatures |
| 5. Contracts | `BankDirectory`, `PobRegistry`, `MerkleSum`, Foundry unit, fuzz, invariant and differential tests, deploy scripts | All contract tests pass; Slither clean of high findings; gas report recorded |
| 6. Chain integration | `Pob.Chain`, `pob chain` commands, `pob verify onchain`, finality rule | A one-day publish is posted to Anvil and read back by the verifier |
| 7. Log, witnesses, escrow | File log, optional witness mode, envelope encryption, `pob escrow open` | Recovered root matches the onchain root |
| 8. Verifier and CLI | `Pob.Verifier`, auditor mode, every `pob` command, exit codes, `--json` | CLI tests cover every command and exit code |
| 9. TypeScript | `js/pob-verify` and `js/pob-verify-chain`; full vector suite | .NET and TypeScript reports match on every vector |
| 10. Demo app and passkeys | `Pob.DemoApp` with passkey sign-in and browser verification | End-to-end test signs in with a virtual authenticator and verifies a proof against the Anvil root |
| 11. Demos | All scenarios on Anvil, deterministic seeds, performance report | Each scenario's expected result is asserted in `Pob.EndToEnd.Tests` |
| 12. Docs site | Every page in section 9, playground, generated CLI and contract reference, demo data, `docs.yml` | Site builds locally with the correct base path; link check and accessibility scan pass |
| 13. Hardening | Review against sections 3, 6, 8 and 12; README, SECURITY, CHANGELOG; final report | Definition of done below is fully met |

### Definition of done

- Every command in section 10 works and is covered by tests.
- Every check in the catalog has a passing and a failing test case.
- All shared test vectors pass in the .NET verifier, the TypeScript verifier and the contract, with matching decisions.
- All demo scenarios produce their expected results on a local Anvil chain.
- Foundry tests, fuzz and invariant suites pass; Slither reports no high-severity findings; a gas report is recorded.
- The passkey demo works end to end with a virtual authenticator in an automated browser test.
- Coverage targets in section 11 are met; no skipped tests; zero build warnings.
- `dotnet format --verify-no-changes`, `forge fmt --check` and TypeScript `tsc --noEmit` pass.
- The docs site builds and would deploy with `docs.yml` once Pages is enabled; the playground verifies the demo artifacts in a browser.
- `spec/SPEC.md` matches the implementation; every deviation has an ADR.
- No hard constraint in section 12 is broken (search the repo for real-looking account numbers, private keys, em dashes and `TODO`).
- A final report in `docs/dev/FINAL-REPORT.md` lists what was built, test and coverage numbers, gas and benchmark results, ADRs, known limits and the owner's remaining tasks.

## 14. Open questions, owner tasks and future work

### Owner tasks (not for the build session)

| ID | Task |
| --- | --- |
| T-01 | Name check: confirm "Proof of Backing", the `pob` tool name and the `pob-verify` package names are free on GitHub, NuGet and npm; pick alternatives if not |
| T-02 | Employer clearance: confirm with the owner's employer that this side project is allowed (see ADR 0001) |
| T-03 | Create the GitHub repository, enable GitHub Pages with the "GitHub Actions" source, and replace `<owner>` in docs and README |
| T-04 | Fill in the security contact in `SECURITY.md` |
| T-05 | Decide whether to publish the NuGet tool and npm packages, and under which names |
| T-06 | Create a fresh testnet-only wallet, get Base Sepolia test ETH from a faucet and an RPC endpoint, then run `pob chain deploy` and post the demo so the docs site can link real testnet transactions |

### Facts to verify (the build should note its findings in ADRs)

- Whether the FDIC custodial accounts rule (12 CFR Part 375) has been finalized and, if so, the exact Appendix A fields, so a matching escrow exporter can be planned.
- The current stable System.CommandLine release for .NET 10 and its API shape.
- Which docs generator l3lint's site uses (copy its setup if the repository is available locally).
- RFC 8785 number serialization: PoB keeps amounts as strings, so only integers such as `tree_size`, `seq` and basis points need JSON numbers; confirm the canonicalizer handles them exactly as RFC 8785 specifies.

### Future work (out of scope for v0.1)

- Balance splitting and zero-knowledge range proofs (as in DAPOL+ and Summa) to reduce leakage and remove reliance on auditor mode.
- A full RFC 9162-style Merkle log with consistency proofs instead of a hash chain.
- Multiple currencies per program and intraday statements.
- An HSM-backed `ISigner` and a bank-side reference service.
- An FDIC Part 375 escrow exporter once a final rule exists.
- Native iOS and Android verifier packages.

## 15. Build prompt for Claude Code

**Setup:** create an empty folder, save this doc exported to Markdown as `spec/SPEC.md`, and (optionally) place the l3lint repository next to it as `../l3lint` so the docs site can match it. Start Claude Code in the folder with Opus 5.5 at `ultracode` effort, the same setup used for l3lint. If the session stops early, start a new one and say: "Continue from docs/dev/PROGRESS.md."

Paste the following as the first message:

```text
You are building Proof of Backing (PoB) v0.1, including its onchain module, from scratch in this repository, in one session, to production quality.

1. SOURCE OF TRUTH
- spec/SPEC.md is the complete specification. Read all of it before writing code. Follow it exactly.
- If the spec is silent or ambiguous, choose the safest reasonable option, record it as an ADR in docs/decisions/ (NNNN-title.md), and update spec/SPEC.md in the same change.
- Never contradict section 3 (cryptography), section 6 (compact messages and contracts) or section 12 (hard constraints).

2. HARD CONSTRAINTS (from section 12, repeated so they are never missed)
- No git push, tags, releases, package publishing, or enabling GitHub Pages. Write workflows only.
- No mainnet and no real funds. Contracts run on local Anvil and Base Sepolia only; deploy commands refuse mainnet chain ids. Never commit keys.
- Public sources only. No employer or financial-institution code, data, names or internal knowledge. Fictional sample names only.
- No real personal or financial data anywhere. All ledgers are generated.
- Protocol crypto from System.Security.Cryptography and WebCrypto only; Solidity signature checks through the P-256 precompile via OpenZeppelin P256.
- Offline by default; no telemetry. Time is always injected.
- Deterministic outputs (signature bytes excepted).
- No TODO stubs, skipped tests, swallowed exceptions, or weakened checks.
- No em dashes in any docs, comments or CLI text.

3. HOW TO WORK
- Create docs/dev/PROGRESS.md first. Keep it current: phase, what is done, what is next, open decisions. Resume from it if interrupted.
- Follow the phases in section 13 in order. End every phase with dotnet build, dotnet test, forge test (from phase 5) and npm test (from phase 9) all green before moving on.
- Write tests first for every primitive in sections 3 to 7, using the RFC known-answer tests listed in section 11.
- Verify current stable versions of Foundry, OpenZeppelin Contracts, Nethereum, viem, Fido2NetLib and SimpleWebAuthn before adding them, and pin them.
- Use subagents for independent work where it helps (for example contracts, the TypeScript packages and the docs site), but keep one integrated, consistent codebase.
- Prefer small, readable types. Public APIs get XML doc comments; contracts get NatSpec. Error codes match the check catalog.

4. WHAT TO BUILD (sections 6, 9 and 10)
- .NET 10: Pob.Core, Pob.Publisher, Pob.Chain, Pob.Verifier, Pob.Witness, Pob.Cli (the pob global tool), Pob.BankSim, Pob.DemoApp, plus the test projects in section 9.
- contracts/: BankDirectory, PobRegistry and MerkleSum in Solidity with Foundry unit, fuzz, invariant and differential tests and deploy scripts.
- js/pob-verify (zero dependencies) and js/pob-verify-chain (viem), with the same results as Pob.Verifier on every test vector.
- Passkey sign-in in Pob.DemoApp (Fido2NetLib and SimpleWebAuthn) with an automated browser test using a virtual authenticator.
- spec/schemas and spec/test-vectors as described in sections 4 and 11.
- demo/: all scenarios in section 11 via pob demo run, posting to a local Anvil chain, asserted in Pob.EndToEnd.Tests.

5. DOCUMENTATION WEBSITE (GitHub Pages)
- Build the full site described in section 9 under docs/, with every listed section and page.
- If ../l3lint exists, reuse its docs generator, theme, layout and Pages workflow so the sites match. Otherwise use Astro Starlight.
- Include the Playground (uses the built pob-verify bundle; nothing is uploaded) and the Demo page with artifacts generated at build time.
- Generate the CLI reference from pob --help, the contract reference from NatSpec, and the demo data from pob demo run during the docs build.
- Add .github/workflows/docs.yml that builds the site with the repository base path and deploys with actions/configure-pages, actions/upload-pages-artifact and actions/deploy-pages on push to main. Do not enable Pages yourself.
- Meet WCAG 2.2 AA and work at phone width. Add a link check and an accessibility scan to CI.

6. QUALITY GATES (sections 11 and 13)
- Zero warnings with TreatWarningsAsErrors; dotnet format --verify-no-changes; forge fmt --check; tsc --noEmit.
- Coverage: 90% lines for Pob.Core and Pob.Verifier, 80% elsewhere; full function coverage for the contracts.
- Every check in the catalog has a passing and a failing test.
- The .NET verifier, the TypeScript verifier and the contract agree on every vector.
- Slither has no high-severity findings. Record a gas report and the 1,000,000-customer benchmark.

7. FINISH
- Complete README, CONTRIBUTING, SECURITY (with a placeholder contact), CHANGELOG, LICENSE (Apache-2.0), NOTICE and CLAUDE.md.
- Do a final review against sections 3, 6, 8 and 12, then fix anything found.
- Search the repository for real-looking account or routing numbers, private keys, em dashes and TODO, and fix any hits.
- Write docs/dev/FINAL-REPORT.md: what was built, test and coverage numbers, gas and benchmark results, ADRs, known limits, and the owner tasks from section 14 that remain.
- Stop after the final report. Do not publish, push or deploy to any public network.
```

## 16. Sources

The problem and the regulatory context:

- [Composable banking and the Synapse collapse](https://www.spark.money/research/fintech-composable-banking-api-architecture), Spark (Sep 2026): $85 million missing; FDIC rule still proposed
- [The $85 million reconciliation gap](https://www.ledgerdrift.com/anatomy/synapse-omnibus-ledger-forensics), LedgerDrift
- [Reconciliation updates](https://reconciliationbyevolve.com/), Evolve Bank & Trust (Jan 2026)
- [The Synapse collapse and fintech regulation](https://www.yalejournal.org/publications/the-synapse-collapse), Yale Journal of International Affairs
- [FDIC proposed rule: Recordkeeping for Custodial Accounts](https://www.govinfo.gov/content/pkg/FR-2024-10-02/html/2024-22565.htm), Federal Register (Oct 2, 2024)
- [12 CFR Part 370, Appendix B: output files structure](https://www.law.cornell.edu/cfr/text/12/appendix-B_to_part_370)

Proofs of liabilities and their known attacks:

- [Breaking the Binding: attacks on the Merkle approach to prove liabilities](https://eprint.iacr.org/2018/1139), Hu, Zhang and Guo
- [Broken Proofs of Solvency in Blockchain Custodial Wallets and Exchanges](https://eprint.iacr.org/2022/043), Chalkias, Chatzigiannis and Ji
- [DAPOL proposal](https://docs.zkproof.org/pages/standards/accepted-workshop3/proposal-dapol.pdf), ZKProof
- [Summa attack vectors](https://hackmd.io/@summa/SJYZUtpA2)
- [Mitigating collusion in proofs of liabilities](https://arxiv.org/pdf/2603.12990) (2026)
- [Proof of reserves: what it proves and what it does not](https://www.thecryptomarketcap.com/posts/proof-of-reserves-what-it-proves-and-what-it-does-not)

Platform choices:

- [What's new in .NET 10 libraries](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-10/libraries) and [Ed25519 in ASP.NET Core](https://mojoauth.com/security-guides/generate-keypair-using-ed25519-with-aspnet-core) (no built-in Ed25519 type, hence ES256)

Onchain module:

- [EIP-7951: Precompile for secp256r1 curve support](https://eips.ethereum.org/EIPS/eip-7951) (address `0x100`, 6,900 gas, Final)
- [Fusaka mainnet announcement](https://blog.ethereum.org/2025/11/06/fusaka-mainnet-announcement)
- [RIP-7212](https://github.com/ethereum/RIPs/blob/master/RIPS/rip-7212.md) and [Base precompiles](https://docs.base.org/base-chain/specs/protocol/execution/evm/precompiles)
- [OpenZeppelin Contracts cryptography utilities (P256)](https://old-docs.openzeppelin.com/contracts/5.x/api/utils/cryptography)
- [Nethereum](https://github.com/Nethereum/Nethereum)

Standards referenced: RFC 7515 (JWS), RFC 7517 (JWK), RFC 7638 (JWK thumbprint), RFC 8785 (JSON canonicalization), RFC 5869 (HKDF), RFC 3339 (timestamps), RFC 9162 (Certificate Transparency 2.0, future log format).
