using System.Globalization;
using System.Runtime.InteropServices;
using Pob.Core.Tree;

// Measures the 1,000,000-customer target in spec section 11. Exits with 1 when a target is missed.
const int customers = 1_000_000;
const int proofs = 1000;
var buildTarget = TimeSpan.FromSeconds(30);
var verifyTarget = TimeSpan.FromSeconds(1);

var clock = TimeProvider.System;
var context = new TreeContext("acme-pay-checking", "2026-11-25T23:59:59-05:00");
var secret = new byte[32];
var entries = new LedgerEntry[customers];
for (var i = 0; i < customers; i++)
{
    entries[i] = new LedgerEntry(string.Create(CultureInfo.InvariantCulture, $"cus_{i:D7}"), (i % 5000) - 10);
}

var start = clock.GetTimestamp();
var tree = MerkleSumTree.Build(context, secret, entries);
var build = clock.GetElapsedTime(start);

var slowest = TimeSpan.Zero;
var total = TimeSpan.Zero;
var failures = 0;
for (var i = 0; i < proofs; i++)
{
    var customer = entries[i * (customers / proofs)].CustomerRef;
    var proof = tree.Prove(customer);
    start = clock.GetTimestamp();
    var code = InclusionVerifier.Check(proof, context.ProgramId, customer, tree.Commitment);
    var elapsed = clock.GetElapsedTime(start);
    failures += code is null ? 0 : 1;
    total += elapsed;
    slowest = elapsed > slowest ? elapsed : slowest;
}

var output = string.Create(
    CultureInfo.InvariantCulture,
    $"""
    Machine: {RuntimeInformation.OSDescription}, {Environment.ProcessorCount} logical processors, {RuntimeInformation.FrameworkDescription}
    Customers: {customers}, tree size: {tree.Commitment.TreeSize}
    Build: {build.TotalSeconds:F2} s (target below {buildTarget.TotalSeconds:F0} s)
    Verify one proof: {(total / proofs).TotalMicroseconds:F1} us average, {slowest.TotalMicroseconds:F1} us slowest of {proofs} (target below {verifyTarget.TotalSeconds:F0} s)
    Failed proofs: {failures}
    """);
Console.WriteLine(output);
return failures == 0 && build < buildTarget && slowest < verifyTarget ? 0 : 1;
