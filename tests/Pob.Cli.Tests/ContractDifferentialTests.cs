using System.Text;
using Pob.Chain;
using Pob.Chain.Tests;
using Pob.Cli.Vectors;
using Pob.Core;
using Pob.Core.Compact;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Json;
using Pob.Core.Jws;
using Pob.Core.Reports;
using Pob.Core.Tree;
using Pob.Verifier;

namespace Pob.Cli.Tests;

/// <summary>
/// Posts every test vector to a local Anvil chain. The contract's decision must match the .NET verifier's (spec section 11).
/// </summary>
public sealed class ContractDifferentialTests : IAsyncLifetime
{
    private readonly VectorKeys _keys = VectorKeys.Open(VectorTests.Committed);
    private AnvilChain _chain = null!;

    public async ValueTask InitializeAsync() => _chain = await AnvilChain.StartAsync();

    public async ValueTask DisposeAsync()
    {
        await _chain.DisposeAsync();
        _keys.Dispose();
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<(RegistryClient Client, string RegistryId)> RegisterAsync(ProgramPublic program)
    {
        var connection = await ChainConnection.SendingAsync(_chain.Rpc, _chain.Key, Cancel);
        var client = await RegistryClient.DeployAsync(connection, Cancel);
        var bank = client.BankMessage(_keys.Bank.PublicKey, new Uri("https://bank.example/jwks.json"));
        await client.RegisterBankAsync(_keys.Bank.PublicKey, bank, CompactSignature.Sign(bank.Preimage(), _keys.Bank), Cancel);
        var message = client.ProgramMessage(program, connection.Sender, _keys.Fintech.PublicKey, ChainMessages.BankId(_keys.Bank.PublicKey));
        var (id, _) = await client.RegisterProgramAsync(
            message, CompactSignature.Sign(message.Preimage(), _keys.Fintech), CompactSignature.Sign(message.Preimage(), _keys.Bank), Cancel);
        return (client, id);
    }

    /// <summary>Posts without any check of our own. Returns null when accepted, otherwise the contract's error.</summary>
    private static async Task<string?> PostAsync(RegistryClient client, string id, Statement statement)
    {
        try
        {
            await client.SubmitAsync(id, statement, statement.Attestations.Select(j => BankAttestation.Parse(JwsCompact.Parse(j).PayloadBytes)), Cancel);
            return null;
        }
        catch (PobException ex) when (ex.Code == ErrorCodes.ChainRefused)
        {
            return ex.Message;
        }
    }

    /// <summary>True when the verifier found a fault in what a contract can see: the compact messages, the attestations or the math.</summary>
    private static bool IsUnsound(VerificationReport report) => report.Checks.Any(c =>
        c.Outcome == CheckOutcome.Fail && CheckCatalog.Find(c.Id)!.Kind == CheckKind.Integrity
        && (c.Id.StartsWith("statement.", StringComparison.Ordinal) || c.Id.StartsWith("attestation.", StringComparison.Ordinal) || c.Id == "reconcile.math"));

    [Fact]
    public async Task The_contract_decides_like_the_verifier_on_every_vector()
    {
        var vectors = VectorTests.CommittedCases();
        var (client, id) = await RegisterAsync(vectors.First(v => v.Name == "valid-three-customers").Program().Program);
        var posted = 0;
        foreach (var vector in vectors.Where(v => v.Chain != ChainDecision.NotApplicable))
        {
            var statement = Statement.Parse(JwsCompact.Parse(vector.Text(VectorFiles.Statement)).PayloadBytes);
            var report = await vector.VerifyAsync(Cancel);
            var snapshot = await _chain.SnapshotAsync();
            // A new connection, because the old one remembers account nonces that the revert takes back.
            var fresh = await RegistryClient.OpenAsync(await ChainConnection.SendingAsync(_chain.Rpc, _chain.Key, Cancel), client.Registry, Cancel);
            var error = await PostAsync(fresh, id, statement);

            (error is null).ShouldBe(vector.Chain == ChainDecision.Accept, $"{vector.Name}: {error}");
            // A proof the parser refuses says nothing about the statement, which is sound in those cases.
            (error is null).ShouldBe(!IsUnsound(report), $"{vector.Name}: {error}");
            if (error is null)
            {
                await CheckStoredAsync(client, id, vector, statement);
            }
            posted++;
            await _chain.RevertAsync(snapshot);
        }
        posted.ShouldBeGreaterThan(45);
    }

    /// <summary>The contract must store what the verifier computed, and fold the proof to the same answer.</summary>
    private static async Task CheckStoredAsync(RegistryClient client, string id, VectorCase vector, Statement statement)
    {
        var stored = (await client.FindStatementAsync(id, 0, finalized: false, Cancel))!;
        stored.Digest.ShouldBe(Hex.Encode(statement.ToCompact().Digest()), vector.Name);
        stored.Status.ShouldBe(statement.Reconciliation.Status, vector.Name);
        stored.CoverageBps.ShouldBe(statement.Reconciliation.CoverageBps, vector.Name);
        if (!vector.Files.TryGetValue(VectorFiles.Proof, out var file) || vector.Name == "invalid-proof-field")
        {
            return;
        }
        var path = InclusionProof.Parse(file).Path;
        // The contract gets a leaf hash, so it cannot see whose account it is.
        var code = InclusionVerifier.Check(path, statement.ProgramId, vector.CustomerRef, statement.Tree);
        var expected = code is null or ErrorCodes.ProofAccount;
        (await client.VerifyInclusionAsync(id, 0, path, Cancel)).ShouldBe(expected, vector.Name);
    }

    [Fact]
    public async Task Only_faults_outside_the_contracts_view_are_not_applicable()
    {
        foreach (var vector in VectorTests.CommittedCases().Where(v => v.Chain == ChainDecision.NotApplicable && v.Kind is VectorKind.Statement or VectorKind.Inclusion))
        {
            var failed = (await vector.VerifyAsync(Cancel)).Checks.Single(c => c.Outcome == CheckOutcome.Fail).Id;
            failed.ShouldBeOneOf("statement.signature", "statement.format", "statement.program", "reconcile.math");
        }
    }

    [Fact]
    public async Task A_posted_log_gives_the_reports_of_the_onchain_vectors()
    {
        var vector = VectorTests.CommittedCases().Single(v => v.Name == "valid-onchain");
        byte[] Public(string path) => vector.Files[VectorFiles.PublicFolder + path];
        var (client, id) = await RegisterAsync(ProgramPublic.Parse(Public(PublicPaths.Program)));
        var folder = Path.Combine(VectorTests.Committed, "cases", vector.Name, "public");
        async Task VerifyAsync(string expected)
        {
            var report = await new OnchainVerifier(new FolderPublicSource(folder), client).VerifyAsync(VectorFactory.ProgramId, 0, vector.Now.Value, Cancel);
            var want = VectorTests.CommittedCases().Single(v => v.Name == expected).Files[VectorFiles.ExpectedReport];
            (report with { Verifier = VectorFiles.VerifierName }).ToCanonicalJson().ShouldBe(CanonicalJson.Canonicalize(want), expected);
        }

        await VerifyAsync("valid-onchain-empty");
        for (var seq = 0; seq < 3; seq++)
        {
            var statement = Statement.Parse(JwsCompact.Parse(Encoding.ASCII.GetString(Public(PublicPaths.Statement(seq)))).PayloadBytes);
            (await PostAsync(client, id, statement)).ShouldBeNull();
            if (seq == 1)
            {
                // Make both days final before the third is posted.
                await _chain.MineAsync(100);
                await VerifyAsync("warn-onchain-not-posted");
            }
        }
        await VerifyAsync("valid-onchain-not-final");
        await _chain.MineAsync(100);
        await VerifyAsync("valid-onchain");
    }

    [Fact]
    public async Task Any_changed_statement_field_is_refused_by_both()
    {
        var vector = VectorTests.CommittedCases().Single(v => v.Name == "valid-items-within-limit");
        var (client, id) = await RegisterAsync(vector.Program().Program);
        var s = Statement.Parse(JwsCompact.Parse(vector.Text(VectorFiles.Statement)).PayloadBytes);
        var r = s.Reconciliation;
        Statement[] changed =
        [
            s with { AsOf = Timestamp.Parse("2026-01-14T23:59:59-05:00") },
            s with { Tree = s.Tree with { RootHash = new byte[32] } },
            s with { Tree = s.Tree with { RootSum = new Amount(1) } },
            s with { Tree = s.Tree with { TreeSize = 8 } },
            s with { Log = s.Log with { Seq = 1 } },
            s with { Log = s.Log with { PrevStatementDigest = new string('1', 64) } },
            s with { Reconciliation = r with { AttestedCash = new Amount(1) } },
            s with { Reconciliation = r with { Items = [] } },
            s with { Reconciliation = r with { Receivables = new Amount(1) } },
            s with { Reconciliation = r with { Status = StatementStatus.Warn } },
        ];
        // The program id is not here: the registry uses the id it was registered with, so it never sees the one in the JSON.
        foreach (var statement in changed)
        {
            statement.Compact.Check(statement.ToCompact().Preimage(), _keys.Fintech.PublicKey).ShouldBe(ErrorCodes.CompactDigest);
            (await PostAsync(client, id, statement)).ShouldNotBeNull();
        }
        (await PostAsync(client, id, s)).ShouldBeNull();
    }
}
