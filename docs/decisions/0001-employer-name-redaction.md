# 0001. Keep employer names out of the repository

- Status: accepted
- Date: 2026-11-26

## Context

The build spec as drafted named the owner's employer in owner task T-02 (section 14). Section 12 (hard constraint 2 in the first spec, 3 in the revised one) says the repository must not contain names or knowledge from the owner's employer or any financial institution. The two rules conflict when the spec itself is committed as `spec/SPEC.md`.

## Decision

The committed `spec/SPEC.md` refers to "the owner's employer" in T-02 instead of a company name. No other part of the spec changes. The same edit was applied again when the revised spec replaced the first one (ADR 0004).

## Consequences

- The repository can be made public without naming the owner's employer.
- The owner still sees the clearance task in section 14 and in the final report.
