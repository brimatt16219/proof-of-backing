using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using Pob.Core.Crypto;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Publisher.Tests;

namespace Pob.Cli.Tests;

/// <summary>Creates keys, a program and a bank from nothing, and runs a whole day with them.</summary>
public sealed class SetupCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pob-setup-").FullName;
    private readonly FakeTimeProvider _clock = new(PublisherFixture.DayOne.Value.AddHours(2));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string At(string name) => Path.Combine(_root, name);

    private async Task<(int Exit, string Output, string Error)> Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await PobApp.RunAsync(args, new CliContext(output, error, _clock, new SystemEntropySource()), Cancel);
        return (exit, output.ToString(), error.ToString());
    }

    private async Task Succeed(params string[] args)
    {
        var result = await Run(args);
        result.Exit.ShouldBe(0, result.Error);
    }

    private Task WriteBankState() => File.WriteAllTextAsync(
        At("bank-state.json"),
        new JsonObject
        {
            ["bank_id"] = "example-bank",
            ["bank_name"] = "Example Bank, N.A.",
            ["signing_key"] = "keys/bank.private.pem",
            ["accounts"] = new JsonArray(new JsonObject
            {
                ["program_id"] = "acme-pay-checking",
                ["fbo_account_id"] = "FBO-001",
                ["currency"] = "USD",
                ["balance"] = "435000",
            }),
        }.ToJsonString(),
        Cancel);

    [Fact]
    public async Task Signing_keys_are_a_private_pem_and_a_jwks()
    {
        var (exit, output, error) = await Run("keys", "generate", "--name", "fintech", "--out", At("new/keys"), "--json");
        exit.ShouldBe(0, error);
        using var signer = new PemFileKeyStore().OpenSigner(At("new/keys/fintech.private.pem"));
        Jwks.Parse(await File.ReadAllTextAsync(At("new/keys/fintech.jwks.json"), Cancel)).Keys.ShouldBe([signer.PublicKey]);
        JsonNode.Parse(output)!["kid"]!.GetValue<string>().ShouldBe(signer.PublicKey.Kid);
        output.ShouldNotContain("PRIVATE KEY");

        var again = await Run("keys", "generate", "--name", "fintech", "--out", At("new/keys"));
        again.Exit.ShouldBe(3);
        again.Error.ShouldContain("publish.exists");
    }

    [Fact]
    public async Task Escrow_keys_cannot_be_used_to_sign()
    {
        await Succeed("keys", "generate", "--name", "escrow", "--out", _root, "--use", "escrow");
        var jwk = Jwk.Parse(await File.ReadAllTextAsync(At("escrow.public.jwk.json"), Cancel));
        (jwk.Alg, jwk.Use, jwk.Kid).ShouldBe((null, null, null));
        using var key = PemFileKeyStore.OpenEcdh(At("escrow.private.pem"));
        Jwk.FromParameters(key.ExportParameters(false)).ShouldBe(jwk);
    }

    [Theory]
    [InlineData("--name", "../x")]
    [InlineData("--name", "")]
    [InlineData("--name", "x", "--use", "other")]
    public async Task Bad_key_options_are_usage_errors(params string[] args)
    {
        (await Run(["keys", "generate", "--out", _root, .. args])).Exit.ShouldBe(64);
        Directory.GetFiles(_root).ShouldBeEmpty();
    }

    [Fact]
    public async Task Program_template_parses_and_is_explained()
    {
        await Succeed("program", "init", "--id", "my-program", "--out", At("program.json"));
        var bytes = await File.ReadAllBytesAsync(At("program.json"), Cancel);
        var config = ProgramConfig.Parse(bytes);
        config.ProgramId.ShouldBe("my-program");
        config.Policy.ShouldBe(Policy.Default);

        var notes = await File.ReadAllTextAsync(At("program.notes.md"), Cancel);
        foreach (var (name, value) in JsonNode.Parse(bytes)!.AsObject())
        {
            notes.ShouldContain($"`{name}");
            foreach (var (inner, _) in value as JsonObject ?? [])
            {
                notes.ShouldContain($"`{name}.{inner}`");
            }
        }
        (await Run("program", "init", "--id", "my-program", "--out", At("program.json"))).Exit.ShouldBe(3);
        (await Run("program", "init", "--id", "not an id", "--out", At("other.json"))).Exit.ShouldBe(3);
        File.Exists(At("other.json")).ShouldBeFalse();
    }

    [Fact]
    public async Task Bank_simulator_reports_bad_state_and_ports()
    {
        (await Run("bank-sim", "serve", "--state", At("none.json"), "--port", "0")).Exit.ShouldBe(64);
        (await Run("bank-sim", "serve", "--state", At("none.json"), "--port", "65536")).Exit.ShouldBe(64);
        await File.WriteAllTextAsync(At("bad.json"), "{}", Cancel);
        (await Run("bank-sim", "serve", "--state", At("bad.json"), "--port", "0")).Exit.ShouldBe(3);
    }

    [Fact]
    public async Task A_whole_day_runs_from_the_command_line_alone()
    {
        await Succeed("keys", "generate", "--name", "fintech", "--out", At("keys"));
        await Succeed("keys", "generate", "--name", "bank", "--out", At("keys"));
        await Succeed("keys", "generate", "--name", "escrow", "--out", At("keys"), "--use", "escrow");
        await Succeed("program", "init", "--id", "acme-pay-checking", "--out", At("program.json"));
        await File.WriteAllBytesAsync(At("ledger.csv"), LedgerCsv.Format(PublisherFixture.Ledger), Cancel);
        await WriteBankState();

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        using var bankOutput = new LineWatcher();
        using var bankError = new StringWriter();
        var bank = PobApp.RunAsync(
            ["bank-sim", "serve", "--state", At("bank-state.json"), "--port", "0", "--json"],
            new CliContext(bankOutput, bankError, _clock, new SystemEntropySource()),
            stop.Token);
        var first = await Task.WhenAny(bankOutput.FirstLine, bank);
        first.ShouldBe(bankOutput.FirstLine, bankError.ToString());
        var address = JsonNode.Parse(await bankOutput.FirstLine)!["address"]!.GetValue<string>();

        var (exit, output, error) = await Run(
            "publish", "--program", At("program.json"), "--ledger", At("ledger.csv"), "--as-of", PublisherFixture.DayOne.Text, "--attestations", address,
            "--public-out", At("public"), "--proofs-out", At("proofs"), "--escrow-out", At("escrow"), "--json");
        exit.ShouldBe(0, error);
        var published = JsonNode.Parse(output)!;
        published["status"]!.GetValue<string>().ShouldBe("PASS");
        published["liabilities"]!.GetValue<string>().ShouldBe("435000");
        published["seq"]!.GetValue<long>().ShouldBe(0);

        await Succeed("verify", "log", "--program", "acme-pay-checking", "--public-dir", At("public"), "--bank-jwks", $"{address}/.well-known/pob/jwks.json");
        var proof = Directory.GetFiles(At("proofs/acme-pay-checking/0")).First();
        var wrong = await Run("verify", "proof", "--proof", proof, "--customer-ref", "nobody", "--public-dir", At("public"), "--json");
        wrong.Exit.ShouldBe(3);
        JsonNode.Parse(wrong.Output)!["balance"].ShouldBeNull();
        JsonNode.Parse(wrong.Output)!["notes"]!.AsArray().Count.ShouldBe(1);

        var audit = await Run("audit", "--escrow", At("escrow/acme-pay-checking/0.escrow.json"), "--key", At("keys/escrow.private.pem"), "--public-dir", At("public"), "--json");
        audit.Exit.ShouldBe(0, audit.Error);
        JsonNode.Parse(audit.Output)!["customers"]!.GetValue<int>().ShouldBe(3);
        var recovery = await Run("escrow", "open", "--bundle", At("escrow/acme-pay-checking/0.escrow.json"), "--key", At("keys/escrow.private.pem"), "--public-dir", At("public"), "--out", At("restored"), "--json");
        JsonNode.Parse(recovery.Output)!["balances"]!.GetValue<int>().ShouldBe(3);

        await stop.CancelAsync();
        (await bank).ShouldBe(0, bankError.ToString());
    }

    [Fact]
    public async Task A_bank_that_never_answers_is_reported()
    {
        // Nothing listens on port 1.
        await Succeed("keys", "generate", "--name", "fintech", "--out", At("keys"));
        await Succeed("keys", "generate", "--name", "bank", "--out", At("keys"));
        await Succeed("keys", "generate", "--name", "escrow", "--out", At("keys"), "--use", "escrow");
        await Succeed("program", "init", "--id", "acme-pay-checking", "--out", At("program.json"));
        await File.WriteAllBytesAsync(At("ledger.csv"), LedgerCsv.Format(PublisherFixture.Ledger), Cancel);
        var result = await Run(
            "publish", "--program", At("program.json"), "--ledger", At("ledger.csv"), "--as-of", PublisherFixture.DayOne.Text, "--attestations", "http://127.0.0.1:1",
            "--public-out", At("public"), "--proofs-out", At("proofs"), "--escrow-out", At("escrow"));
        result.Exit.ShouldBe(3);
        result.Error.ShouldContain("publish.input");
    }

    /// <summary>A writer that completes a task with its first line.</summary>
    private sealed class LineWatcher : StringWriter
    {
        private readonly TaskCompletionSource<string> _first = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<string> FirstLine => _first.Task;

        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            _first.TrySetResult(value ?? string.Empty);
        }
    }
}
