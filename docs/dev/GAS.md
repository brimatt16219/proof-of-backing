# Gas report

Measured on 2026-11-28 with Foundry 1.10.1 and solc 0.8.39 (1000 optimizer runs). The highest value over all tests is shown. Programs have two FBO accounts, so a post checks three signatures.

```
forge test --gas-report
POB_EXPECT_P256_PRECOMPILE=true FOUNDRY_PROFILE=osaka forge test --gas-report
```

| Function | With the precompile (Osaka) | Solidity fallback (Prague) |
| --- | --- | --- |
| `BankDirectory.registerBank` | 147,505 | 380,289 |
| `BankDirectory.rotateKey` | 83,317 | 534,820 |
| `PobRegistry.registerProgram` | 261,611 | 715,057 |
| `PobRegistry.postStatement` | 215,398 | 902,933 |
| `PobRegistry.verifyInclusion` (2 levels) | 13,954 | 13,954 |

| Contract | Runtime size | Limit |
| --- | --- | --- |
| `BankDirectory` | 5,279 bytes | 24,576 bytes |
| `PobRegistry` | 12,950 bytes | 24,576 bytes |
