# Benchmarks

Targets come from spec section 11. Run them with:

```
dotnet run --project tools/Pob.Benchmarks -c Release
```

## .NET, 2026-11-28

Machine: Intel Core i7-6700K, 8 logical processors, Windows 10 (10.0.19045), .NET 10.0.11.

Input: 1,000,000 customers, 1,048,576 leaves. Three runs.

| Measure | Target | Result |
| --- | --- | --- |
| Build the tree | below 30 s | 7.95 s to 9.77 s |
| Verify one proof, average of 1,000 | below 1 s | 20 to 21 microseconds |
| Verify one proof, slowest of 1,000 | below 1 s | 1.4 ms |

Escrow of the same ledger has no target. Sealing took 4.75 s and opening 4.74 s. The bundle was 104 MiB.

These proof runs time the tree part of proof verification only. Signature checks are added in piece 11, and the TypeScript numbers in piece 14.
