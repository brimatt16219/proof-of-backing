# 0010. Bank directory and the Foundry project

- Status: accepted
- Date: 2026-11-28

## Context

Section 6 says a bank registers its key under a `bankId` with a signature by that key. That proves the key is the sender's. It does not prove the name is. Anyone could take "example-bank" first. The signed messages are also not bound to a chain or contract, so a registration could be replayed elsewhere.

## Decision

- `bankId` is the hash of the bank's first key: `SHA256("pob/0.1/bank" 0x00 || x || y)`. Nobody can claim another bank's id. It stays the same when the key is rotated.
- Who the bank is in the real world is checked offchain. Verifiers compare the directory key with the JWKS the bank publishes, and the URL with `jwksUrlHash`.
- The registration digest is `SHA256("pob/0.1/bank-register" 0x00 || u256be(chain id) || contract address || bankId || jwksUrlHash)`. The key is bound through `bankId`.
- The rotation digest is `SHA256("pob/0.1/bank-rotate" 0x00 || u256be(chain id) || contract address || bankId || u64be(current key version) || new x || new y)`. Both the current key and the new key sign it. Section 6 asks only for the current key, but then a bank could rotate to a key it does not hold.
- A key can be used once in the directory, ever, by any bank.
- Only the current key is accepted for new statements. If a bank rotates between signing and posting, it signs the attestations again.
- Deployed code is compiled for Prague, which every target chain runs. Tests run twice: on Prague, where the Solidity fallback is used, and on Osaka, where the EIP-7951 precompile is used. A test checks which path is active.
- Dependencies are pinned in `contracts/package-lock.json`: OpenZeppelin Contracts 5.6.1 and forge-std 1.17.0 by commit. Install scripts are off. The compiler is 0.8.39 and Foundry is 1.10.1.
- `forge coverage` needs `--ir-minimum`, because OpenZeppelin `P256` does not compile without the optimizer.

## Consequences

- Claiming a name in advance and replaying a registration are both impossible.
- People must look up a bank by key or JWKS, not by a readable name.
