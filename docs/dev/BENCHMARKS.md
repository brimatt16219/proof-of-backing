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
| Verify statement and proof, average of 1,000 | below 1 s | 3.63 ms |
| Verify statement and proof, slowest of 1,000 | below 1 s | 31.8 ms |
| Build a whole day, without writing files | none | 11.78 s |

Escrow of the same ledger has no target. Sealing took 4.75 s and opening 4.74 s. The bundle was 104 MiB.

The first two proof rows time the tree part only. The statement rows also check every signature, the attestations and the math. The TypeScript numbers are below.

## TypeScript, 2026-11-30

Same machine, Node 26.13.1. `npm run bench` in `js/pob-verify`: a statement with its signatures and a path of 20 steps (1,048,576 leaves), 1,000 times.

| Measure | Target | Result |
| --- | --- | --- |
| Verify statement and proof, average | below 1 s | 4.60 ms |
| Verify statement and proof, slowest | below 1 s | 19.2 ms |

## Demo scenarios, 2026-11-30

Same machine. 50,000 customers, every day posted to a local Anvil chain. The target is below two minutes each.

| Scenario | Days | Time |
| --- | --- | --- |
| `healthy` | 30 | 66 s |
| `synapse-drift` | 30 | 74 s |
| `omission` | 10 | 25 s |
| `split-view` | 10 | 28 s |
| `reconciling-abuse` | 15 | 32 s |
| `stale` | 10 | 22 s |
| `escrow-recovery` | 20 | 51 s |
