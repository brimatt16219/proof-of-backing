using System.Text;
using Pob.Core;
using Pob.Core.Compact;
using Pob.Core.Escrow;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Onchain;
using Pob.Core.Reports;
using Pob.Core.Tree;
using Pob.Publisher;
using Pob.Publisher.Tests;
using Pob.Verifier;

namespace Pob.Chain.Tests;

/// <summary>Publishes to a local Anvil chain and reads it back.</summary>
public sealed class RegistryClientTests : IAsyncLifetime
{
    private static readonly Uri JwksUrl = new("https://bank.example/.well-known/pob/jwks.json");

    private readonly PublisherFixture _f = new();
    private AnvilChain _chain = null!;
    private RegistryClient _client = null!;
    private ChainConnection _connection = null!;
    private string _registryId = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static Timestamp DayOne => PublisherFixture.DayOne;

    private static Timestamp DayTwo => PublisherFixture.DayTwo;

    public async ValueTask InitializeAsync()
    {
        _chain = await AnvilChain.StartAsync();
        _connection = await ChainConnection.SendingAsync(_chain.Rpc, _chain.Key, Cancel);
        _client = await RegistryClient.DeployAsync(_connection, Cancel);
    }

    public async ValueTask DisposeAsync()
    {
        await _chain.DisposeAsync();
        _f.Dispose();
    }

    private Task RegisterBankAsync()
    {
        var key = _f.Bank.Keys.Keys[0];
        var message = _client.BankMessage(key, JwksUrl);
        return _client.RegisterBankAsync(key, message, _f.Bank.ApproveDirectory(message), Cancel);
    }

    private async Task RegisterAsync(Policy? policy = null)
    {
        await RegisterBankAsync();
        using var program = LoadedProgram.Load(_f.ConfigPath, new PemFileKeyStore());
        var published = policy is null ? program.Public : program.Public with { Policy = policy };
        var message = _client.ProgramMessage(published, _connection.Sender, program.Signer.PublicKey, ChainMessages.BankId(_f.Bank.Keys.Keys[0]));
        (_registryId, _) = await _client.RegisterProgramAsync(message, CompactSignature.Sign(message.Preimage(), program.Signer), _f.Bank.ApproveProgram(message), Cancel);
    }

    private async Task PublishAndPostAsync(Timestamp asOf) =>
        await _client.PostAsync(_registryId, _f.Publish(asOf).Statement, _f.Bank.Keys, Cancel);

    private Task<VerificationReport> VerifyAsync(DateTimeOffset? now = null, IRegistryReader? reader = null, long from = 0) =>
        new OnchainVerifier(new FolderPublicSource(_f.ProgramFolder), reader ?? _client).VerifyAsync(PublisherFixture.ProgramId, from, now ?? DayOne.Value.AddHours(3), Cancel);

    private static CheckResult Check(VerificationReport report, string id) => report.Checks.Single(c => c.Id == id);

    [Fact]
    public async Task One_published_day_is_posted_and_read_back()
    {
        await RegisterAsync();
        await PublishAndPostAsync(DayOne);

        var report = await VerifyAsync();

        report.Status.ShouldBe(ReportStatus.Pass, Encoding.UTF8.GetString(report.ToCanonicalJson()));
        report.AsOf!.Text.ShouldBe(DayOne.Text);
        Check(report, "chain.finality").Outcome.ShouldBe(CheckOutcome.PendingOnchain);
        Check(report, "chain.statement_match").Outcome.ShouldBe(CheckOutcome.Pass);
        VerificationReport.Parse(report.ToCanonicalJson()).Status.ShouldBe(ReportStatus.Pass);

        var statement = await _client.FindStatementAsync(_registryId, 0, false, Cancel);
        statement!.RootSum.ShouldBe(new Amount(435000));
        statement.Status.ShouldBe(StatementStatus.Pass);
        statement.AsOfUnix.ShouldBe(DayOne.UnixSeconds);
        statement.PostedAtUnix.ShouldBeGreaterThan(DayOne.UnixSeconds);
    }

    [Fact]
    public async Task Statements_become_final()
    {
        await RegisterAsync();
        await PublishAndPostAsync(DayOne);
        await _chain.MineAsync(200);

        Check(await VerifyAsync(), "chain.finality").Outcome.ShouldBe(CheckOutcome.Pass);
    }

    [Fact]
    public async Task A_shortfall_is_recorded_onchain_as_fail()
    {
        await RegisterAsync();
        await PublishAndPostAsync(DayOne);
        _f.Clock.Advance(TimeSpan.FromDays(1));
        _f.Bank.SetBalance(PublisherFixture.ProgramId, "FBO-001", new Amount(300000));
        await PublishAndPostAsync(DayTwo);

        var report = await VerifyAsync(DayTwo.Value.AddHours(3));

        report.Status.ShouldBe(ReportStatus.Fail);
        Check(report, "reconcile.coverage").Detail.ShouldContain("7701");
        (await _client.FindProgramAsync(_registryId, Cancel))!.Count.ShouldBe(2);
        (await VerifyAsync(DayTwo.Value.AddHours(3), from: 1)).Status.ShouldBe(ReportStatus.Fail);
    }

    [Fact]
    public async Task A_small_gap_and_large_items_are_warnings()
    {
        await RegisterAsync();
        _f.Bank.SetBalance(PublisherFixture.ProgramId, "FBO-001", new Amount(399990));
        await PublishAndPostAsync(DayOne);
        Check(await VerifyAsync(), "reconcile.coverage").Outcome.ShouldBe(CheckOutcome.Warn);

        _f.Clock.Advance(TimeSpan.FromDays(1));
        var items = new ReconcilingItemsFile(PublisherFixture.ProgramId, DayTwo, [new ReconcilingItem("other", true, new Amount(4000), "")]);
        await _client.PostAsync(_registryId, _f.Publish(DayTwo, items: items).Statement, _f.Bank.Keys, Cancel);
        var report = await VerifyAsync(DayTwo.Value.AddHours(3));
        Check(report, "reconcile.limit").Outcome.ShouldBe(CheckOutcome.Warn);
        Check(report, "reconcile.coverage").Outcome.ShouldBe(CheckOutcome.Pass);
        report.Status.ShouldBe(ReportStatus.Warn);
    }

    [Fact]
    public async Task Two_statements_for_one_day_are_refused_by_the_contract()
    {
        await RegisterAsync();
        await PublishAndPostAsync(DayOne);
        using var other = LoadedProgram.Load(_f.ConfigPath, new PemFileKeyStore());
        var second = new DayPublisher(_f.Clock, new CountingEntropy()).Publish(new PublishRequest
        {
            Program = other,
            AsOf = DayOne,
            Ledger = [new("cus_000001", 1)],
            Attestations = _f.Bank.Attest(PublisherFixture.ProgramId, DayOne),
            Folders = new PublishFolders(Path.Combine(_f.Root, "public2"), Path.Combine(_f.Root, "proofs2"), Path.Combine(_f.Root, "escrow2")),
        });

        var ex = await Should.ThrowAsync<PobException>(() => _client.PostAsync(_registryId, second.Statement, _f.Bank.Keys, Cancel));
        ex.Code.ShouldBe(ErrorCodes.ChainRefused);
        ex.Message.ShouldContain("BadSequence");
    }

    [Fact]
    public async Task Published_files_that_differ_from_the_chain_are_invalid()
    {
        await RegisterAsync();
        await PublishAndPostAsync(DayOne);
        Directory.Delete(_f.Folders.PublicOut, recursive: true);
        Directory.Delete(_f.Folders.ProofsOut, recursive: true);
        Directory.Delete(_f.Folders.EscrowOut, recursive: true);
        _f.Publish(DayOne, ledger: [new("cus_000001", 1)]);

        var report = await VerifyAsync();
        report.Status.ShouldBe(ReportStatus.Invalid);
        Check(report, "chain.statement_match").Outcome.ShouldBe(CheckOutcome.Fail);
    }

    [Fact]
    public async Task Missing_tampered_and_malformed_files_are_invalid()
    {
        await RegisterAsync();
        await PublishAndPostAsync(DayOne);
        var path = Path.Combine(_f.ProgramFolder, "statements", "0.jws");
        var good = await File.ReadAllTextAsync(path, Cancel);

        await File.WriteAllTextAsync(path, good[..^6] + "AAAAAA", Cancel);
        Check(await VerifyAsync(), "statement.signature").Outcome.ShouldBe(CheckOutcome.Fail);

        using (var program = LoadedProgram.Load(_f.ConfigPath, new PemFileKeyStore()))
        {
            await File.WriteAllTextAsync(path, Core.Jws.PobJws.Sign(JwsTypes.Statement, "{}"u8.ToArray(), program.Signer), Cancel);
        }
        Check(await VerifyAsync(), "statement.format").Outcome.ShouldBe(CheckOutcome.Fail);

        File.Delete(path);
        var report = await VerifyAsync();
        Check(report, "chain.sequence").Detail.ShouldContain("not published");
        report.Status.ShouldBe(ReportStatus.Invalid);
    }

    [Fact]
    public async Task A_statement_missing_onchain_is_invalid()
    {
        await RegisterAsync();
        await PublishAndPostAsync(DayOne);
        Check(await VerifyAsync(reader: new HidingReader(_client)), "chain.sequence").Detail.ShouldContain("missing onchain");
    }

    [Fact]
    public async Task A_published_day_that_is_not_posted_yet_is_pending()
    {
        await RegisterAsync();
        _f.Publish(DayOne);
        var report = await VerifyAsync();
        report.Status.ShouldBe(ReportStatus.Pass);
        Check(report, "chain.finality").Detail.ShouldContain("not posted yet");
    }

    [Theory]
    [InlineData(1, ReportStatus.Pass)]
    [InlineData(2, ReportStatus.Warn)]
    [InlineData(4, ReportStatus.Fail)]
    public async Task A_program_that_stops_posting_warns_and_then_fails(int days, ReportStatus status)
    {
        await RegisterAsync();
        await PublishAndPostAsync(DayOne);
        (await VerifyAsync(DayOne.Value.AddDays(days))).Status.ShouldBe(status);
    }

    [Fact]
    public async Task A_policy_that_differs_from_the_chain_is_invalid()
    {
        await RegisterAsync(new Policy(9000, 50));
        _f.Publish(DayOne);
        var report = await VerifyAsync();
        report.Status.ShouldBe(ReportStatus.Invalid);
        Check(report, "chain.program").Detail.ShouldContain("policy");
    }

    [Fact]
    public async Task An_unregistered_program_is_invalid()
    {
        _f.Publish(DayOne);
        Check(await VerifyAsync(), "chain.program").Detail.ShouldContain("not registered");
        var ex = await Should.ThrowAsync<PobException>(() => new OnchainVerifier(new FolderPublicSource(_f.ProgramFolder), _client).VerifyAsync("other", 0, DayOne.Value, Cancel));
        ex.Code.ShouldBe(ErrorCodes.ChainProgram);
    }

    [Fact]
    public async Task Offline_messages_equal_the_contracts_digests()
    {
        // Registration succeeds only when the contract computes the same digests and ids.
        await RegisterAsync();
        var program = await _client.FindProgramAsync(_registryId, Cancel);
        program!.ProgramKey.ShouldBe(Hex.Encode(CompactKeys.ForProgram(PublisherFixture.ProgramId)));
        program.BankId.ShouldBe(Hex.Encode(ChainMessages.BankId(_f.Bank.Keys.Keys[0])));
        program.FintechKeyThumbprint.ShouldBe(_f.FintechKeys.Keys[0].Thumbprint);
        program.BankKeyThumbprint.ShouldBe(_f.Bank.Keys.Keys[0].Thumbprint);
        program.FboKeys.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Refusals_name_the_contract_error()
    {
        await RegisterBankAsync();
        (await Should.ThrowAsync<PobException>(RegisterBankAsync)).Message.ShouldContain("KeyAlreadyUsed");
        _f.Publish(DayOne);
        using var program = LoadedProgram.Load(_f.ConfigPath, new PemFileKeyStore());
        var message = _client.ProgramMessage(program.Public, _connection.Sender, program.Signer.PublicKey, new byte[32]);
        var signature = CompactSignature.Sign(message.Preimage(), program.Signer);
        (await Should.ThrowAsync<PobException>(() => _client.RegisterProgramAsync(message, signature, signature, Cancel))).Message.ShouldContain("UnknownBank");
    }

    [Fact]
    public async Task Forged_attestations_are_refused_before_sending()
    {
        await RegisterAsync();
        var day = _f.Publish(DayOne);
        using var stranger = EcdsaSigner.Generate();
        (await Should.ThrowAsync<PobException>(() => _client.PostAsync(_registryId, day.Statement, new Jwks([stranger.PublicKey]), Cancel))).Code.ShouldBe("attestation.signature");
    }

    [Fact]
    public void The_bank_approves_only_its_own_accounts()
    {
        using var program = LoadedProgram.Load(_f.ConfigPath, new PemFileKeyStore());
        var fewer = program.Public with { FboAccounts = ["FBO-001"] };
        var message = _client.ProgramMessage(fewer, _connection.Sender, program.Signer.PublicKey, new byte[32]);
        Should.Throw<PobException>(() => _f.Bank.ApproveProgram(message)).Code.ShouldBe(ErrorCodes.ChainProgram);
    }

    [Fact]
    public async Task Reading_works_without_a_key_and_sending_does_not()
    {
        var reader = await ChainConnection.ReadOnlyAsync(_chain.Rpc, Cancel);
        var client = await RegistryClient.OpenAsync(reader, _client.Registry, Cancel);
        client.Directory.ShouldBe(_client.Directory);
        (await client.FindProgramAsync(new string('0', 64), Cancel)).ShouldBeNull();
        (await client.FindStatementAsync(new string('0', 64), 0, true, Cancel)).ShouldBeNull();
        Should.Throw<PobException>(() => reader.Sender).Code.ShouldBe(ErrorCodes.ChainRpc);
        var nowhere = ChainAddress.Parse("0x" + new string('1', 40));
        (await Should.ThrowAsync<PobException>(() => RegistryClient.OpenAsync(reader, nowhere, Cancel))).Code.ShouldBe(ErrorCodes.ChainRpc);
    }

    [Fact]
    public async Task Missing_endpoints_are_reported()
    {
        (await Should.ThrowAsync<PobException>(() => ChainConnection.ReadOnlyAsync(new Uri("http://127.0.0.1:1/"), Cancel))).Code.ShouldBe(ErrorCodes.ChainRpc);
    }

    private async Task<EscrowRecovery> RecoverAsync(IRegistryReader? reader = null)
    {
        var bundle = EscrowBundle.Parse(await File.ReadAllBytesAsync(Path.Combine(_f.Folders.EscrowOut, PublisherFixture.ProgramId, "0.escrow.json"), Cancel));
        return await new EscrowVerifier(new FolderPublicSource(_f.ProgramFolder), new PipeEscrowFormat(), reader ?? _client)
            .OpenAsync(bundle, _f.EscrowKey, DayOne.Value.AddHours(3), Cancel);
    }

    [Fact]
    public async Task An_escrowed_ledger_matches_the_onchain_root()
    {
        await RegisterAsync();
        var day = _f.Publish(DayOne);
        await _client.PostAsync(_registryId, day.Statement, _f.Bank.Keys, Cancel);

        var recovery = await RecoverAsync();
        recovery.Report.Status.ShouldBe(ReportStatus.Pass);
        Check(recovery.Report, "chain.statement_match").Outcome.ShouldBe(CheckOutcome.Pass);
        Check(recovery.Report, "chain.finality").Outcome.ShouldBe(CheckOutcome.PendingOnchain);

        // Rebuild the tree from the recovered ledger and compare it with the registry directly.
        var secret = new PipeEscrowFormat().Read(EscrowCipher.Open(day.Escrow, _f.EscrowKey)).Manifest.DailySecret;
        var tree = MerkleSumTree.Build(new TreeContext(PublisherFixture.ProgramId, DayOne.Text), secret.Span, recovery.Ledger!, day.Statement.Tree.TreeSize);
        var onchain = await _client.FindStatementAsync(_registryId, 0, finalized: false, Cancel);
        Hex.Encode(tree.Commitment.RootHash.Span).ShouldBe(onchain!.RootHash);
        tree.Commitment.RootSum.ShouldBe(onchain.RootSum);
    }

    [Fact]
    public async Task An_escrowed_ledger_that_is_not_onchain_is_not_restored()
    {
        _f.Publish(DayOne);
        var recovery = await RecoverAsync();
        Check(recovery.Report, "chain.program").Outcome.ShouldBe(CheckOutcome.Fail);
        recovery.Ledger.ShouldBeNull();

        await RegisterAsync();
        recovery = await RecoverAsync();
        Check(recovery.Report, "chain.statement_match").Detail.ShouldContain("not onchain");
        recovery.Ledger.ShouldBeNull();
    }

    [Fact]
    public async Task An_escrowed_ledger_with_another_onchain_statement_is_not_restored()
    {
        await RegisterAsync();
        await PublishAndPostAsync(DayOne);
        Directory.Delete(_f.Folders.PublicOut, recursive: true);
        Directory.Delete(_f.Folders.ProofsOut, recursive: true);
        Directory.Delete(_f.Folders.EscrowOut, recursive: true);
        _f.Publish(DayOne, ledger: [new("cus_000001", 1)]);

        var recovery = await RecoverAsync();
        Check(recovery.Report, "chain.statement_match").Detail.ShouldContain("differs");
        Check(recovery.Report, "escrow.root_match").Outcome.ShouldBe(CheckOutcome.Pass);
        recovery.Ledger.ShouldBeNull();
    }

    private async Task<ProofResult> VerifyProofAsync(IRegistryReader? reader = null)
    {
        var account = Hex.Encode(TreeHash.Account(PublisherFixture.ProgramId, "cus_000001"));
        var file = await File.ReadAllBytesAsync(Path.Combine(_f.Folders.ProofsOut, PublisherFixture.ProgramId, "0", $"{account}.json"), Cancel);
        return await new ProofVerifier(_ => new FolderPublicSource(_f.ProgramFolder), reader ?? _client)
            .VerifyAsync(file, "cus_000001", new VerifySettings(DayOne.Value.AddHours(3)), Cancel);
    }

    [Fact]
    public async Task A_customer_proof_is_checked_against_the_onchain_root()
    {
        await RegisterAsync();
        var day = _f.Publish(DayOne);
        var pending = await VerifyProofAsync();
        pending.Report.Status.ShouldBe(ReportStatus.Pass);
        Check(pending.Report, "chain.finality").Detail.ShouldContain("not posted yet");
        Check(pending.Report, "log.business_days").Outcome.ShouldBe(CheckOutcome.Pass);
        pending.Report.Checks.ShouldNotContain(c => c.Id == "chain.statement_match");

        await _client.PostAsync(_registryId, day.Statement, _f.Bank.Keys, Cancel);
        var posted = await VerifyProofAsync();
        posted.Report.Status.ShouldBe(ReportStatus.Pass);
        posted.Balance.ShouldBe(new Amount(125000));
        Check(posted.Report, "chain.statement_match").Outcome.ShouldBe(CheckOutcome.Pass);
        Check(posted.Report, "chain.program").Outcome.ShouldBe(CheckOutcome.Pass);
        posted.Report.Checks.ShouldNotContain(c => c.Id == "log.business_days");

        // The chain counts one statement but does not return it.
        Check((await VerifyProofAsync(new HidingReader(_client))).Report, "chain.statement_match").Detail.ShouldContain("not onchain");
    }

    [Fact]
    public async Task A_customer_proof_for_a_statement_that_differs_onchain_is_invalid()
    {
        await RegisterAsync();
        await PublishAndPostAsync(DayOne);
        Directory.Delete(_f.Folders.PublicOut, recursive: true);
        Directory.Delete(_f.Folders.ProofsOut, recursive: true);
        Directory.Delete(_f.Folders.EscrowOut, recursive: true);
        _f.Publish(DayOne, ledger: [new("cus_000001", 1)]);

        var result = await VerifyProofAsync();
        result.Report.Checks.Single(c => c.Outcome == CheckOutcome.Fail).Id.ShouldBe("chain.statement_match");
        result.Balance.ShouldBeNull();
    }

    [Fact]
    public async Task A_customer_proof_of_an_unregistered_program_is_invalid()
    {
        _f.Publish(DayOne);
        Check((await VerifyProofAsync()).Report, "chain.program").Outcome.ShouldBe(CheckOutcome.Fail);
    }

    private sealed class HidingReader(IRegistryReader inner) : IRegistryReader
    {
        public Task<OnchainProgram?> FindProgramAsync(string registryId, CancellationToken cancellationToken) => inner.FindProgramAsync(registryId, cancellationToken);

        public Task<OnchainStatement?> FindStatementAsync(string registryId, long seq, bool finalized, CancellationToken cancellationToken) => Task.FromResult<OnchainStatement?>(null);
    }
}
