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
3. **Anyone verifies** that the committed total is covered by the bank's signed balance, and each customer verifies that their own balance is inside the commitment, without seeing anyone else's.
4. **A signed, encrypted copy** of the customer-level ledger goes into escrow every day, so balances can be restored within days if the fintech fails.

### Goals

- A precise, versioned protocol spec (v0.1) with canonical encodings and test vectors.
- A .NET 10 reference implementation: core library, publisher CLI, verifier CLI, bank simulator, statement log with witness signatures, and escrow export.
- A zero-dependency TypeScript verifier that apps can embed, producing identical results to the .NET verifier on the shared test vectors.
- An end-to-end demo that replays a Synapse-style failure and shows PoB flagging the gap on day one.

### Non-goals (v0.1)

- No real bank, core banking or BaaS integrations. The bank side is a simulator plus a documented API a real bank could implement.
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
2. **Bank attestation.** The bank signs one attestation per FBO account with its ES256 key and serves it at its attestation endpoint. Its public keys are published as a JWKS.
3. **Tree.** The publisher builds a Merkle sum tree over every customer's positive balance at `T` (section 3). Overdrawn customers are reported separately as an aggregate receivable, never as negative leaves.
4. **Reconciliation.** The publisher compares the tree total with the sum of bank-attested balances, applies only disclosed reconciling items, and computes a status (section 5).
5. **Statement.** The publisher signs a daily statement holding the root, total, attestations, reconciliation and status (section 4), and appends it to the program's statement log (section 6).
6. **Proofs.** The publisher emits one inclusion proof per customer. The app delivers each proof only to its owner.
7. **Escrow.** The publisher exports the full customer-level ledger, encrypts it to the escrow agent's key, signs it, and delivers it (section 7).
8. **Checks.** Witnesses verify and co-sign the new log checkpoint. Verifiers recompute coverage. Customers verify their own proofs whenever they open the app.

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

JWS and key conventions (ADR 0002): every protected header is the canonical JSON of exactly `alg`, `kid` and `typ`, so its serialized member order is `alg`, `kid`, `typ`. `kid` is the RFC 7638 thumbprint of a key in the relevant JWKS. Signatures are the 64-byte `r || s` form from RFC 7518 section 3.4. All base64url text is unpadded and must be the canonical encoding. JWKs must be EC P-256 with only the members `kty`, `crv`, `x`, `y`, `kid`, `alg` (`ES256`) and `use` (`sig`); a `kid` that is not the key's thumbprint, or a private member `d`, is rejected. Strict JSON parsing also rejects duplicate member names, comments, trailing commas, a byte order mark and lone surrogates.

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

Header `customer_ref,balance`. `balance` is a signed integer string in minor units (negative means overdrawn). Duplicate `customer_ref` values are a hard error.

### Reconciling items input (`reconciling.json`, private, may be empty)

Disclosed, categorized differences between bank cash and customer liabilities at cutoff, such as ACH credits received by the bank but not yet posted to customers. Each item: `kind` (one of `pending_ach_credit`, `pending_ach_debit`, `card_settlement_in_transit`, `fee_income_unswept`, `other`), `direction` (`adds_to_cash` or `subtracts_from_cash`), `amount`, `note`.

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
  "nonce": "9f2c41d08a7b6e35"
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
    "reconciling_bps": 4,
    "status": "PASS",
    "policy": { "warn_floor_bps": 9990, "max_reconciling_bps": 50 }
  },
  "escrow": { "bundle_hash": "<64 hex>", "recipient_kid": "<thumbprint>" },
  "log": { "seq": 412, "prev_entry_hash": "<64 hex>" },
  "published_at": "2026-11-26T02:00:00-05:00"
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

`status` is `PASS`, `WARN`, `FAIL` (economics) or `INVALID` (any cryptographic or format check failed). Check ids form a fixed, documented catalog (for example `statement.signature`, `attestation.signature`, `attestation.freshness`, `proof.path_length`, `proof.root_match`, `log.chain`, `log.witness_quorum`, `reconcile.coverage`). Exit codes for CLIs: 0 PASS, 1 WARN, 2 FAIL, 3 INVALID, 64 usage error.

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

The policy values are part of the signed statement so verifiers judge each day by the rules the fintech committed to. Verifiers may apply stricter local policy and must say so in the report.

### Why reconciling items are limited

Real programs always have timing differences (ACH and card settlement), so a strict "cash equals liabilities" rule would fail every day. Allowing unlimited reconciling items would let a fintech explain away a real hole. PoB allows them only if each one is categorized and disclosed in the signed statement, and flags the day as WARN once they exceed the policy limit. Auditor mode (section 11) can request evidence for each item.

### What the customer sees

| Status | App message (suggested) |
| --- | --- |
| PASS | "Verified: your balance is included and fully backed at Example Bank as of Nov 25." |
| WARN | "Included, with notes: see today's reconciliation details." |
| FAIL | "Not fully backed as of Nov 25: shortfall of $X. See details." |
| INVALID | "Could not verify today's proof." |

## 6. Statement log and witnesses

A proof only means something if everyone sees the same statement. Without a shared log, a fintech could hand each customer a different root that happens to include them. PoB prevents this with an append-only, hash-chained log per program plus independent witnesses who co-sign it.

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
- Verifiers require a quorum of known witnesses (configured per verifier; default 1 of the program's listed witnesses in v0.1, recommended 2 or more in production).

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

## 7. Ledger escrow

In the Synapse collapse the customer-level records were held by the failed middleware, so even banks that were still operating could not say who owned what. PoB's escrow makes the customer-level ledger independently recoverable and provably consistent with what was published.

### Plaintext

UTF-8 text. The first line is a canonical JSON manifest; the remaining lines are pipe-delimited records with no padding (the same conventions as FDIC Part 370's output files):

```
{"v":"pob/0.1","typ":"pob.escrow-manifest","program_id":"acme-pay-checking","as_of":"2026-11-25T23:59:59-05:00","statement_id":"<64 hex>","daily_secret":"<64 hex>","record_count":51234,"liabilities":"2639870000","receivables":"41200"}
customer_ref|acct|balance
cus_000001|<64 hex>|125000
cus_000002|<64 hex>|-4100
```

Because the manifest includes the day's `daily_secret`, a trustee can rebuild the exact tree and every inclusion proof.

### Envelope (JSON, given to the escrow agent; its hash is public)

- Generate an ephemeral P-256 key pair; run ECDH with the recipient's public key.
- Derive a 32-byte key with HKDF-SHA-256 (random 32-byte salt, info `pob/0.1/escrow`).
- Encrypt with AES-256-GCM (random 12-byte nonce). The additional authenticated data is the canonical JSON of the envelope header (`program_id`, `as_of`, `statement_id`, `recipient_kid`, `epk`).
- Envelope fields: `v`, `typ` (`pob.escrow-bundle`), the header fields, `hkdf_salt`, `nonce`, `ciphertext` and `tag` (base64url).
- `bundle_hash` = SHA-256 of the canonical envelope. It goes into the signed statement, which binds the escrow to the day's published commitment.

### Recovery check

`pob escrow open` decrypts with the recipient's private key, rebuilds the Merkle sum tree from the records and the `daily_secret`, and confirms the rebuilt root equals the statement's root. A matching root proves the escrowed ledger is the same ledger customers verified against.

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

### Data protection rules

- No customer identifier, name, account number or balance other than the requesting customer's own appears in any public file.
- `customer_ref` stays private; only salted hashes of the account commitment ever leave the publisher.
- The publisher never logs balances or `customer_ref` values at Info level or above.
- Keys are loaded through an `ISigner` / `IKeyStore` abstraction; the reference implementation reads PEM files and refuses world-readable private key files on Unix.

## 9. Architecture, tech stack and repo layout

### Stack

| Area | Choice |
| --- | --- |
| Core, CLI, simulators | .NET 10, C# (latest), nullable enabled, warnings as errors |
| Crypto | `System.Security.Cryptography` only (SHA-256, HMAC, ECDsa P-256, ECDiffieHellman, HKDF, AesGcm) |
| CLI parsing | System.CommandLine |
| Bank simulator | ASP.NET Core minimal API |
| .NET tests | xUnit plus FsCheck property tests |
| Embeddable verifier | TypeScript (strict), ES modules, zero runtime dependencies, WebCrypto and BigInt only; runs in browsers and Node 22+ |
| JS tests | `node:test` |
| Docs site | Same generator, theme and layout as l3lint's docs site; if that repository is not available locally, Astro Starlight |
| Hosting | GitHub Pages, deployed by GitHub Actions (`actions/deploy-pages`) |
| License | Apache-2.0 |

### Components

| Project | Responsibility |
| --- | --- |
| `Pob.Core` | Amounts, canonical JSON (RFC 8785), domain-separated hashing, Merkle sum tree, proofs, JWS and JWKS, data models, reconciliation math, log hashing, escrow crypto |
| `Pob.Publisher` | Reads program config, ledger CSV and reconciling items; fetches or loads attestations; builds tree, statement, proofs, log entry, checkpoint and escrow; writes the public file layout |
| `Pob.Verifier` | Verifies statements, proofs, logs and witness quorums; auditor mode over a full escrow or leaf file; emits verification reports |
| `Pob.Witness` | Keeps per-program witness state; co-signs checkpoints; writes fork evidence |
| `Pob.Cli` | The `pob` .NET global tool wrapping all of the above |
| `Pob.BankSim` | Simulated partner bank: holds FBO balances, signs attestations, serves JWKS, supports fault injection for demos |
| `js/pob-verify` | Customer-side verifier for apps and the docs playground; identical results to `Pob.Verifier` on all test vectors |
| `docs/` | Documentation website with an in-browser verification playground |

### Repository layout

```
proof-of-backing/
  spec/
    SPEC.md                    # this document
    schemas/                   # JSON Schemas for every format
    test-vectors/              # shared vectors used by .NET and TS tests
  src/
    Pob.Core/
    Pob.Publisher/
    Pob.Verifier/
    Pob.Witness/
    Pob.Cli/
    Pob.BankSim/
  tests/
    Pob.Core.Tests/
    Pob.Publisher.Tests/
    Pob.Verifier.Tests/
    Pob.Witness.Tests/
    Pob.Cli.Tests/
    Pob.EndToEnd.Tests/
  js/pob-verify/
    src/  test/  package.json  tsconfig.json
  demo/
    scenarios/                 # healthy, synapse-drift, omission, split-view, stale
    run-demo.ps1  run-demo.sh
  docs/                        # documentation website source
  .github/workflows/
    ci.yml                     # build, test, format, vector parity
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
| Home | What PoB is in one paragraph, the Synapse story in three sentences, the daily-cycle diagram, links to quickstart and playground |
| Getting started | Install the `pob` tool from a local build; run the healthy demo in five minutes; read a verification report |
| Concepts | Programs and FBO accounts; the Merkle sum tree; reconciliation and statuses; statement log and witnesses; ledger escrow |
| Guides | For fintechs: publish daily. For banks: implement the attestation endpoint and JWKS. For app developers: embed `pob-verify` and show results. For auditors and witnesses: run checks, co-sign, read fork evidence |
| Reference | Protocol spec (from `spec/SPEC.md`), JSON Schemas, CLI reference generated from `pob --help`, check catalog, exit codes, test vectors |
| Playground | Paste or load a statement, checkpoint and inclusion proof; verify fully in the browser with `pob-verify`; nothing is uploaded |
| Demo | The Synapse-style replay: a day-by-day table of coverage and status, with links to that day's real artifacts generated at build time |
| Security | Threat model, what PoB does not catch, detection-probability math, how to report a vulnerability |
| Project | FAQ, roadmap, changelog, license, contributing |

The docs build must generate the demo artifacts and the CLI reference from the code, so the site can never drift from the implementation. It must meet WCAG 2.2 AA (headings, contrast, keyboard use, labelled form fields in the playground) and work at phone width.

## 10. CLI and HTTP API reference

### `pob` commands

| Command | What it does |
| --- | --- |
| `pob keys generate --name <n> --out <dir>` | Creates a P-256 key pair: private PEM (mode 600) and public JWKS with an RFC 7638 `kid` |
| `pob program init --id <id> --out program.json` | Writes a commented program config template |
| `pob publish --program <file> --ledger <csv> --as-of <rfc3339> --attestations <dir or url> --public-out <dir> --proofs-out <dir> --escrow-out <dir> [--reconciling <file>]` | Runs the full daily cycle for one program and day; refuses to overwrite an existing `seq` |
| `pob verify statement --statement <file or url> [--bank-jwks ...] [--fintech-jwks ...]` | Checks signatures, attestations, reconciliation math and status |
| `pob verify proof --proof <file> --customer-ref <ref> --public-dir <dir or url> [--quorum <n>]` | Full customer check: proof, statement, checkpoint, witness quorum |
| `pob verify log --public-dir <dir or url> [--from-seq <n>]` | Walks the hash chain and checks every statement and checkpoint |
| `pob audit --escrow <bundle> --key <pem> --public-dir <dir>` | Auditor mode: decrypts escrow, checks unique accounts, rebuilds the root, recomputes totals |
| `pob witness cosign --public-dir <dir> --state <file> --key <pem> --id <witness_id>` | Verifies chain extension and writes a co-signature or fork evidence |
| `pob escrow open --bundle <file> --key <pem> --public-dir <dir> --out <dir>` | Decrypts and runs the recovery check |
| `pob bank-sim serve --state <file> --port <n>` | Starts the simulated bank (also runnable as `Pob.BankSim`) |
| `pob demo run --scenario <name> --days <n> --out <dir>` | Generates a full multi-day scenario with the bank simulator, publisher, witnesses and verifier |
| `pob vectors generate --out <dir>` and `pob vectors check --dir <dir>` | Creates and checks the shared, deterministic test vectors |

Global options: `--json` (machine-readable output), `--quiet`, `--no-color`. Exit codes: 0 PASS, 1 WARN, 2 FAIL, 3 INVALID, 64 usage error, 70 internal error. Every command works fully offline when given files instead of URLs.

### Bank attestation API (what a real bank would implement)

| Method and path | Returns |
| --- | --- |
| `GET /.well-known/pob/jwks.json` | The bank's current and recently retired signing keys |
| `GET /pob/v1/programs/{program_id}/attestations?as_of=<rfc3339>` | `{"attestations": ["<JWS>", ...]}` for every FBO account in the program |

Authentication between fintech and bank (mutual TLS or OAuth 2.0 client credentials) is out of scope for v0.1 but documented in the bank guide. The simulator implements these two routes without authentication plus admin routes for demos (set balance, inject delay, sign a wrong date).

### Customer proof API (documented pattern, not built)

`GET /pob/v1/me/proof?as_of=latest`, authenticated as the customer, returns that customer's inclusion proof. Apps then fetch the public statement, checkpoint and co-signatures from the static layout and verify locally.

### `pob-verify` (TypeScript) API

```ts
verifyStatement(input: {
  statementJws: string; fintechJwks: Jwks; bankJwks: Jwks; now: Date;
}): Promise<VerificationReport>;

verifyInclusion(input: {
  proof: InclusionProof; customerRef: string; statementJws: string;
  checkpointJws: string; cosignatures: string[]; witnessJwks: Record<string, Jwks>;
  quorum: number; fintechJwks: Jwks; bankJwks: Jwks; now: Date;
}): Promise<VerificationReport>;
```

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
- Reconciliation status is monotonic: adding cash never lowers the status; adding liabilities never raises it.
- Canonicalize, parse, canonicalize is idempotent.

### Shared test vectors (`spec/test-vectors/`)

A directory of small, readable cases, each a folder with inputs, expected outputs and an `expected-report.json`. Valid cases: 1 customer, 3 customers, a power-of-two count, overdrawn customers, zero liabilities, reconciling items within and over the limit. Invalid cases: bad signature, wrong `kid`, wrong `as_of`, wrong program, tampered sibling hash, tampered sibling sum, shortened path, overflow, non-canonical JSON, unknown field, broken log chain, missing witness quorum.

ECDSA signatures are randomized, so vectors are generated once with fixed keys stored in the vectors folder and then committed. `pob vectors check` recomputes every deterministic value and verifies every signature. Both the .NET and TypeScript test suites must run the full vector set and produce identical reports (CI compares them byte for byte after canonicalization).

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

All scenarios are seeded and deterministic (apart from signature bytes), run in under two minutes each, and produce the artifacts the docs site's Demo page publishes.

### Non-functional tests

- 1,000,000-customer tree: build in under 30 seconds and verify one proof in under one second in both verifiers (record the machine in the report).
- Line coverage at least 90% for `Pob.Core` and `Pob.Verifier`, 80% elsewhere.
- The docs site builds in CI, passes a link check, and passes an automated accessibility scan with no serious issues.

## 12. Engineering standards and hard constraints

### Hard constraints (never break these)

1. **No git remote operations and no publishing.** Do not push, tag, create releases, publish to NuGet or npm, or enable GitHub Pages. Write the workflows; the owner runs them. Local commits are allowed only if the owner asks.
2. **Employer separation.** Use only public sources. No code, data, product names, internal terms or knowledge from the owner's employer or any financial institution. Sample names are fictional ("Acme Pay", "Example Bank, N.A.").
3. **No real personal or financial data.** All ledgers are generated. No real account numbers, routing numbers, names or SSNs anywhere, including tests and docs.
4. **No third-party crypto.** Only `System.Security.Cryptography` in .NET and WebCrypto in TypeScript. No hand-rolled primitives beyond the spec's composition of standard ones.
5. **Offline by default.** No network calls except to URLs the user passes explicitly and the local bank simulator. No telemetry.
6. **Determinism.** Same inputs and keys produce the same trees, proofs, reports and file layouts (signature bytes excepted). Time is always injected (`TimeProvider` in .NET, a `now` argument in TypeScript).
7. **Spec is the source of truth.** If code and spec disagree, fix the code. If the spec is wrong or ambiguous, write the decision in `docs/decisions/` (ADR format) and update the spec text in `spec/SPEC.md` in the same change.
8. **No shortcuts.** No `TODO` stubs in shipped paths, no skipped or ignored tests, no catching and swallowing exceptions, no weakening a check to make a test pass.
9. **Writing style.** No em dashes in any documentation, comments or CLI text. Plain language; short sentences.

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
| 0. Scaffold | Solution, projects, `Directory.*.props`, `global.json`, CI skeleton, `CLAUDE.md`, `docs/dev/PROGRESS.md` | Empty solution builds and an empty test runs in CI config |
| 1. Primitives | Amounts, canonical JSON, tagged hashing, HMAC, JWS ES256 sign and verify, JWKS and thumbprints | All RFC known-answer tests pass |
| 2. Tree | Merkle sum tree, padding tiers, ordering, proof generation and verification | Property tests pass; 1M-leaf benchmark recorded |
| 3. Formats | Models, strict parsing, JSON Schemas, reconciliation math and statuses, check catalog | Schema and reconciliation tests pass |
| 4. Publisher and bank | `Pob.Publisher`, `Pob.BankSim` with fault injection, `pob publish` | One-day publish produces the full public and private layout |
| 5. Log and witnesses | Log entries, checkpoints, co-signatures, witness state, fork evidence | Split-view test produces fork evidence |
| 6. Escrow | Envelope encryption, `pob escrow open`, recovery check | Recovered root matches the statement |
| 7. Verifier and CLI | `Pob.Verifier`, auditor mode, every `pob` command, exit codes, `--json` | CLI tests cover every command and exit code |
| 8. TypeScript verifier | `js/pob-verify` with the same checks; full vector suite | .NET and TypeScript reports match on every vector |
| 9. Demos | All seven scenarios, deterministic seeds, performance report | Each scenario's expected result is asserted in `Pob.EndToEnd.Tests` |
| 10. Docs site | Every page in section 9, playground, generated CLI reference and demo data, `docs.yml` for GitHub Pages | Site builds locally with the correct base path, link check and accessibility scan pass |
| 11. Hardening | Review pass against sections 3, 8 and 12; README, SECURITY, CHANGELOG; final report | Definition of done below is fully met |

### Definition of done

- Every command in section 10 works and is covered by tests.
- Every check in the catalog has a passing and a failing test case.
- All shared test vectors pass in both verifiers with identical canonical reports.
- All seven demo scenarios produce their expected results.
- Coverage targets in section 11 are met; no skipped tests; zero build warnings.
- `dotnet format --verify-no-changes` passes; TypeScript `tsc --noEmit` passes.
- The docs site builds and would deploy with `docs.yml` once Pages is enabled; the playground verifies the demo artifacts in a browser.
- `spec/SPEC.md` matches the implementation; every deviation has an ADR.
- No hard constraint in section 12 is broken (search the repo for real-looking account numbers, em dashes and `TODO`).
- A final report in `docs/dev/FINAL-REPORT.md` lists what was built, test and coverage numbers, benchmark results, ADRs, known limits and the owner's remaining tasks.

## 14. Open questions, owner tasks and future work

### Owner tasks (not for the build session)

| ID | Task |
| --- | --- |
| T-01 | Name check: confirm "Proof of Backing", the `pob` tool name and the `pob-verify` package name are free on GitHub, NuGet and npm; pick alternatives if not |
| T-02 | Employer clearance: confirm with the owner's employer that this side project is allowed (see ADR 0001) |
| T-03 | Create the GitHub repository, enable GitHub Pages with the "GitHub Actions" source, and replace `<owner>` in docs and README |
| T-04 | Fill in the security contact in `SECURITY.md` |
| T-05 | Decide whether to publish the NuGet tool and npm package, and under which names |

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
You are building Proof of Backing (PoB) v0.1 from scratch in this repository, in one session, to production quality.

1. SOURCE OF TRUTH
- spec/SPEC.md is the complete specification. Read all of it before writing code. Follow it exactly.
- If the spec is silent or ambiguous, choose the safest reasonable option, record it as an ADR in docs/decisions/ (NNNN-title.md), and update spec/SPEC.md in the same change.
- Never contradict section 3 (cryptography) or section 12 (hard constraints).

2. HARD CONSTRAINTS (from section 12, repeated so they are never missed)
- No git push, tags, releases, package publishing, or enabling GitHub Pages. Write workflows only.
- Public sources only. No employer or financial-institution code, data, names or internal knowledge. Fictional sample names only.
- No real personal or financial data anywhere. All ledgers are generated.
- Crypto from System.Security.Cryptography and WebCrypto only. No third-party crypto packages.
- Offline by default; no telemetry. Time is always injected.
- Deterministic outputs (signature bytes excepted).
- No TODO stubs, skipped tests, swallowed exceptions, or weakened checks.
- No em dashes in any docs, comments or CLI text.

3. HOW TO WORK
- Create docs/dev/PROGRESS.md first. Keep it current: phase, what is done, what is next, open decisions. Resume from it if interrupted.
- Follow the phases in section 13 in order. End every phase with dotnet build, dotnet test (and npm test from phase 8) all green before moving on.
- Write tests first for every primitive in sections 3 to 7, using the RFC known-answer tests listed in section 11.
- Use subagents for independent work where it helps (for example the TypeScript verifier and the docs site), but keep one integrated, consistent codebase.
- Prefer small, readable types. Public APIs get XML doc comments. Error codes match the check catalog.

4. WHAT TO BUILD (sections 9 and 10)
- .NET 10: Pob.Core, Pob.Publisher, Pob.Verifier, Pob.Witness, Pob.Cli (the pob global tool), Pob.BankSim, plus the test projects listed in section 9.
- js/pob-verify: strict TypeScript, zero runtime dependencies, browser and Node 22+, same results as Pob.Verifier on every test vector.
- spec/schemas: a JSON Schema for every format in sections 4, 6 and 7.
- spec/test-vectors: the valid and invalid cases in section 11, with committed fixed test keys.
- demo/: all seven scenarios in section 11 via pob demo run, deterministic and asserted in Pob.EndToEnd.Tests.

5. DOCUMENTATION WEBSITE (GitHub Pages)
- Build the full site described in section 9 under docs/, with every listed section and page.
- If ../l3lint exists, reuse its docs generator, theme, layout and Pages workflow so the two sites match. Otherwise use Astro Starlight.
- Include the in-browser Playground (uses the built pob-verify bundle; nothing is uploaded) and the Demo page with artifacts generated at build time.
- Generate the CLI reference from pob --help and the demo data from pob demo run during the docs build, so the site cannot drift from the code.
- Add .github/workflows/docs.yml that builds the site with the repository base path and deploys with actions/configure-pages, actions/upload-pages-artifact and actions/deploy-pages on push to main. Do not enable Pages yourself.
- Meet WCAG 2.2 AA and work at phone width. Add a link check and an accessibility scan to CI.

6. QUALITY GATES (section 11 and 13)
- Zero warnings with TreatWarningsAsErrors; dotnet format --verify-no-changes; tsc --noEmit.
- Coverage: 90% lines for Pob.Core and Pob.Verifier, 80% elsewhere.
- Every check in the catalog has a passing and a failing test.
- .NET and TypeScript verification reports match byte for byte (after canonicalization) on all vectors.
- 1,000,000-customer benchmark: record build time and single-proof verify time in both verifiers.

7. FINISH
- Complete README, CONTRIBUTING, SECURITY (with a placeholder contact), CHANGELOG, LICENSE (Apache-2.0), NOTICE and CLAUDE.md.
- Do a final review against sections 3, 8 and 12, then fix anything found.
- Search the repository for real-looking account or routing numbers, em dashes and TODO, and fix any hits.
- Write docs/dev/FINAL-REPORT.md: what was built, test and coverage numbers, benchmark results, ADRs, known limits, and the owner tasks from section 14 that remain.
- Stop after the final report. Do not publish or push anything.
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

Standards referenced: RFC 7515 (JWS), RFC 7517 (JWK), RFC 7638 (JWK thumbprint), RFC 8785 (JSON canonicalization), RFC 5869 (HKDF), RFC 3339 (timestamps), RFC 9162 (Certificate Transparency 2.0, future log format).
