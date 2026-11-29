using System.Security.Cryptography;
using Microsoft.Extensions.Time.Testing;
using Pob.BankSim;
using Pob.Core;
using Pob.Core.Crypto;
using Pob.Core.Formats;
using Pob.Core.Keys;

namespace Pob.Cli.Tests;

public sealed class PublishCommandTests : IDisposable
{
    private const string AsOf = "2026-11-23T23:59:59-05:00";

    private readonly string _root = Directory.CreateTempSubdirectory("pob-cli-").FullName;
    private readonly FakeTimeProvider _clock = new(Timestamp.Parse(AsOf).Value.AddHours(1));
    private readonly SimulatedBank _bank;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public PublishCommandTests()
    {
        _bank = new SimulatedBank("example-bank", "Example Bank, N.A.", EcdsaSigner.Generate(), [new SimulatedAccount("acme", "FBO-001", "USD", new Amount(10000))], _clock, new SystemEntropySource());
        using var fintech = EcdsaSigner.Generate();
        using var escrow = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        fintech.WritePrivatePem(At("fintech.pem"));
        File.WriteAllBytes(At("bank.jwks.json"), _bank.Keys.ToCanonicalJson());
        File.WriteAllText(At("escrow.jwk.json"), Jwk.FromParameters(escrow.ExportParameters(false)).ToJsonNode().ToJsonString());
        File.WriteAllBytes(At("program.json"), new ProgramConfig
        {
            ProgramId = "acme",
            FintechId = "acme-pay",
            FintechName = "Acme Pay",
            Currency = "USD",
            CutoffTimeZone = "America/New_York",
            MinTreeSize = 4,
            Bank = new ProgramBank("example-bank", "bank.jwks.json", ["FBO-001"]),
            SigningKeyPath = "fintech.pem",
            EscrowRecipientPath = "escrow.jwk.json",
            Policy = Policy.Default,
        }.ToCanonicalJson());
        File.WriteAllText(At("ledger.csv"), "customer_ref,balance\na,9000\nb,1000\n");
    }

    public void Dispose()
    {
        _bank.Dispose();
        _output.Dispose();
        _error.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private string At(string name) => Path.Combine(_root, name);

    private void SaveAttestation(Amount? balance = null)
    {
        if (balance is { } value)
        {
            _bank.SetBalance("acme", "FBO-001", value);
        }
        Directory.CreateDirectory(At("attestations"));
        File.WriteAllText(Path.Combine(At("attestations"), "FBO-001.jws"), _bank.Attest("acme", Timestamp.Parse(AsOf))[0]);
    }

    private Task<int> Publish(string? attestations = null, string asOf = AsOf, string ledger = "ledger.csv", params string[] more) => PobApp.RunAsync(
        [
            "publish", "--program", At("program.json"), "--ledger", At(ledger), "--as-of", asOf,
            "--attestations", attestations ?? At("attestations"), "--public-out", At("public"), "--proofs-out", At("proofs"), "--escrow-out", At("escrow"),
            .. more,
        ],
        new CliContext(_output, _error, _clock, new SystemEntropySource()));

    [Theory]
    [InlineData(10000UL, 0, "PASS", "Shortfall:     0")]
    [InlineData(9995UL, 1, "WARN", "Shortfall:     5")]
    [InlineData(9000UL, 2, "FAIL", "Shortfall:     1000")]
    public async Task Exit_code_follows_the_status(ulong balance, int exit, string status, string shortfall)
    {
        SaveAttestation(new Amount(balance));

        (await Publish()).ShouldBe(exit, _error.ToString());

        _output.ToString().ShouldContain($"Status:        {status}");
        _output.ToString().ShouldContain(shortfall);
        File.Exists(Path.Combine(At("public"), "programs", "acme", "log", "entries", "0.json")).ShouldBeTrue();
    }

    [Fact]
    public async Task Publishes_from_the_bank_api()
    {
        var app = BankApp.Build(_bank, 0, _clock, () => { });
        await using (app)
        {
            await app.StartAsync(TestContext.Current.CancellationToken);
            (await Publish(app.Urls.Single())).ShouldBe(0, _error.ToString());
        }
    }

    [Fact]
    public async Task Reconciling_items_are_read()
    {
        SaveAttestation(new Amount(9980));
        var items = new ReconcilingItemsFile("acme", Timestamp.Parse(AsOf), [new ReconcilingItem("pending_ach_credit", true, new Amount(20), "")]);
        await File.WriteAllBytesAsync(At("items.json"), items.ToCanonicalJson(), TestContext.Current.CancellationToken);
        (await Publish(more: ["--reconciling", At("items.json")])).ShouldBe(0, _error.ToString());
    }

    [Fact]
    public async Task Protocol_errors_exit_with_invalid_and_the_code()
    {
        SaveAttestation();
        (await Publish()).ShouldBe(0);
        (await Publish()).ShouldBe(3);
        _error.ToString().ShouldContain("error publish.time:");
        (await Publish(asOf: "yesterday")).ShouldBe(3);
        _error.ToString().ShouldContain("error format.timestamp:");
    }

    [Fact]
    public async Task Missing_options_and_files_are_usage_errors()
    {
        (await PobApp.RunAsync(["publish"], new CliContext(_output, _error, _clock, new SystemEntropySource()), TestContext.Current.CancellationToken)).ShouldBe(64);
        (await PobApp.RunAsync(["nonsense"], new CliContext(_output, _error, _clock, new SystemEntropySource()), TestContext.Current.CancellationToken)).ShouldBe(64);
        SaveAttestation();
        (await Publish(ledger: "missing.csv")).ShouldBe(64);
        _error.ToString().ShouldContain("error usage:");
    }

    [Fact]
    public async Task Unwritable_output_is_an_internal_error()
    {
        SaveAttestation();
        await File.WriteAllTextAsync(At("public"), "a file, not a folder", TestContext.Current.CancellationToken);
        (await Publish()).ShouldBe(70);
        _error.ToString().ShouldContain("error internal:");
    }

    [Fact]
    public async Task Output_never_shows_customers()
    {
        await File.WriteAllTextAsync(At("ledger.csv"), "customer_ref,balance\nsecret-customer,10000\n", TestContext.Current.CancellationToken);
        SaveAttestation();
        (await Publish()).ShouldBe(0);
        _output.ToString().ShouldNotContain("secret-customer");
    }
}
