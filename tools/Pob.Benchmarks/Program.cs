using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Pob.Core.Escrow;
using Pob.Core.Formats;
using Pob.Core.Keys;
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

// Escrow: no target in the spec, but the whole ledger must fit in one bundle.
var asOf = Timestamp.Parse(context.AsOf);
var digest = new string('0', 64);
var manifest = new EscrowManifest
{
    ProgramId = context.ProgramId,
    AsOf = asOf,
    StatementDigest = digest,
    DailySecret = secret,
    RecordCount = customers,
    Liabilities = tree.Commitment.RootSum,
    Receivables = tree.Receivables,
};
using var agent = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
var agentJwk = Jwk.FromParameters(agent.ExportParameters(includePrivateParameters: false));
var format = new PipeEscrowFormat();
start = clock.GetTimestamp();
var bundle = EscrowCipher.Seal(context.ProgramId, asOf, digest, format.Write(manifest, entries), agentJwk).ToCanonicalJson();
var seal = clock.GetElapsedTime(start);
start = clock.GetTimestamp();
var contents = format.Read(EscrowCipher.Open(EscrowBundle.Parse(bundle), agent));
var open = clock.GetElapsedTime(start);
failures += contents.Records.Count == customers ? 0 : 1;

var output = string.Create(
    CultureInfo.InvariantCulture,
    $"""
    Machine: {RuntimeInformation.OSDescription}, {Environment.ProcessorCount} logical processors, {RuntimeInformation.FrameworkDescription}
    Customers: {customers}, tree size: {tree.Commitment.TreeSize}
    Build: {build.TotalSeconds:F2} s (target below {buildTarget.TotalSeconds:F0} s)
    Verify one proof: {(total / proofs).TotalMicroseconds:F1} us average, {slowest.TotalMicroseconds:F1} us slowest of {proofs} (target below {verifyTarget.TotalSeconds:F0} s)
    Escrow: seal {seal.TotalSeconds:F2} s, open {open.TotalSeconds:F2} s, bundle {bundle.Length / 1048576.0:F0} MiB
    Failures: {failures}
    """);
Console.WriteLine(output);
return failures == 0 && build < buildTarget && slowest < verifyTarget ? 0 : 1;
