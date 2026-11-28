# 0011. Registry details

- Status: accepted
- Date: 2026-11-28

## Context

Three gaps in section 6 matter for safety:

1. Programs are stored under `programKey`. Anyone could register "acme-pay-checking" first.
2. Bank attestations are public and name only the program. An impostor with its own fintech key could register the same program name with the real bank, reuse the real attestations, and post its own roots as fully backed.
3. Statement digests do not bind a chain or contract.

Statement and attestation digests are normative, so they stay as they are.

## Decision

- A program is stored under `registryId = SHA256("pob/0.1/program" 0x00 || programKey || fintech x || fintech y || bankId)`. Nobody can take another fintech's entry. Functions and events use `registryId`, and `ProgramRegistered` links it to `programKey`.
- `registerProgram` needs two signatures over one digest: the fintech's and the bank's. The bank thereby agrees to the fintech, the FBO accounts and the policy. This closes gap 2.
- That digest is `SHA256("pob/0.1/program-register" 0x00 || u256be(chain id) || contract || poster || programKey || fintech x || fintech y || bankId || u16be(warn floor) || u16be(item limit) || fboKeys...)`. A program exists only where both parties signed for it, so a statement cannot be posted on another chain or contract. This closes gap 3.
- `fboKeys` are strictly ascending, 1 to 100 of them. Attestations are passed in that order, so each account is attested exactly once.
- The first `seq` is 0 and the first previous digest is zero, like the file log.
- A cutoff in the future is refused. Otherwise a fintech could block its own program for good.
- Amount limits match .NET: no amount, no cash plus additions, and no sum of items above 2^62 - 1, and adjusted cash is not negative.
- Only the bank's current key counts when a statement is posted.
- The stored and emitted `coverageBps` is capped at 10000.
- `statement(programKey, seq)` is named `statementAt`, because `Statement` is a type.
- The contract does not check the 36-hour and missed-day rules. It stores `postedAt` so that verifiers can.
- The deploy script has an allow list of chain ids: 31337 and 84532. A list of forbidden mainnets could never be complete.

## Accepted limits

- The fintech key and the poster cannot change. If either is lost or stolen, the program starts again under a new id.
- Verifiers must compare the fintech key and the bank id with what they trust offchain. A program name alone proves nothing.
- Slither reports two low findings: a comparison with the block time, where a shift of seconds is harmless, and the upper-case name of an immutable.

## Consequences

- The bank simulator must also sign program registrations (phase 6).
- A bank takes part once when a program is set up.
