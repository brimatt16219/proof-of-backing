# Programs and FBO accounts

A **program** is one fintech's customer balances at one bank. The bank holds the money in one or more pooled accounts, "for benefit of" (FBO) the customers. The bank knows the total. The fintech's sub-ledger says who owns how much of it.

A program's public description lists its FBO accounts by opaque labels, its currency, its policy and its witnesses. It is published on the first day and never changes. If it has to change, a new program starts. Otherwise a fintech could quietly drop an account or loosen a limit.

Every declared account must be attested exactly once every day. A missing, repeated or extra account makes the day INVALID.

A statement covers one cutoff, such as 23:59:59 in New York. The exact text of the timestamp is part of every hash, so a proof for one day is worth nothing on another.
