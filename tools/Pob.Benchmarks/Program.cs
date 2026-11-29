using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Pob.Core.Attestations;
using Pob.Core.Escrow;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Reports;
using Pob.Core.Tree;
using Pob.Publisher;
using Pob.Verifier;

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

// The full customer check from files: the statement with its signatures, then the proof.
using var fintech = EcdsaSigner.Generate();
using var bank = EcdsaSigner.Generate();
var program = new ProgramPublic
{
    ProgramId = context.ProgramId,
    FintechId = "acme-pay",
    FintechName = "Acme Pay",
    Currency = "USD",
    BankId = "example-bank",
    FboAccounts = ["FBO-001"],
    Witnesses = [],
    Policy = Policy.Default,
};
var cash = tree.Commitment.RootSum;
var draft = new AttestationDraft(program.BankId, "Example Bank, N.A.", program.ProgramId, "FBO-001", asOf, "USD", cash, asOf, "0011223344556677");
start = clock.GetTimestamp();
var day = DayBuilder.Build(
    new DayInputs
    {
        Program = program,
        MinTreeSize = MerkleSumTree.DefaultMinTreeSize,
        AsOf = asOf,
        PublishedAt = asOf,
        Ledger = entries,
        Attestations = [AttestationIssuer.Issue(draft, bank)],
        AttestedBalances = [cash],
        Items = [],
        Position = LogPosition.Start,
        DailySecret = secret,
        EscrowRecipient = agentJwk,
    },
    fintech,
    format);
var publish = clock.GetElapsedTime(start);
var files = new ProgramFiles(program, new Jwks([fintech.PublicKey]), new Jwks([bank.PublicKey]));
var customerTotal = TimeSpan.Zero;
var customerSlowest = TimeSpan.Zero;
for (var i = 0; i < proofs; i++)
{
    var customer = entries[i * (customers / proofs)].CustomerRef;
    var proofFile = day.Prove(customer).ToCanonicalJson();
    start = clock.GetTimestamp();
    var statement = StatementVerifier.Verify(day.StatementJws, files, new VerifySettings(asOf.Value));
    var code = InclusionVerifier.Check(InclusionProof.Parse(proofFile).Path, program.ProgramId, customer, tree.Commitment);
    var elapsed = clock.GetElapsedTime(start);
    failures += statement.Status == ReportStatus.Pass && code is null ? 0 : 1;
    customerTotal += elapsed;
    customerSlowest = elapsed > customerSlowest ? elapsed : customerSlowest;
}

var output = string.Create(
    CultureInfo.InvariantCulture,
    $"""
    Machine: {RuntimeInformation.OSDescription}, {Environment.ProcessorCount} logical processors, {RuntimeInformation.FrameworkDescription}
    Customers: {customers}, tree size: {tree.Commitment.TreeSize}
    Build: {build.TotalSeconds:F2} s (target below {buildTarget.TotalSeconds:F0} s)
    Verify one proof: {(total / proofs).TotalMicroseconds:F1} us average, {slowest.TotalMicroseconds:F1} us slowest of {proofs} (target below {verifyTarget.TotalSeconds:F0} s)
    Escrow: seal {seal.TotalSeconds:F2} s, open {open.TotalSeconds:F2} s, bundle {bundle.Length / 1048576.0:F0} MiB
    Build a whole day: {publish.TotalSeconds:F2} s
    Verify statement and proof: {(customerTotal / proofs).TotalMilliseconds:F2} ms average, {customerSlowest.TotalMilliseconds:F1} ms slowest of {proofs} (target below {verifyTarget.TotalSeconds:F0} s)
    Failures: {failures}
    """);
Console.WriteLine(output);
return failures == 0 && build < buildTarget && slowest < verifyTarget && customerSlowest < verifyTarget ? 0 : 1;
