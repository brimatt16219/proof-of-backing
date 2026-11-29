using System.Text.RegularExpressions;
using Pob.Chain.Tests;
using Pob.Core;
using Pob.Core.Crypto;
using Pob.Core.Tree;
using Pob.Publisher.Tests;

namespace Pob.Cli.Tests;

/// <summary>Runs the chain commands against a local Anvil chain.</summary>
public sealed partial class ChainCommandTests : IAsyncLifetime
{
    private readonly PublisherFixture _f = new();
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();
    private AnvilChain _chain = null!;

    public async ValueTask InitializeAsync()
    {
        _chain = await AnvilChain.StartAsync();
        _f.BankSigner.WritePrivatePem(At("bank.private.pem"));
    }

    public async ValueTask DisposeAsync()
    {
        await _chain.DisposeAsync();
        _f.Dispose();
        _output.Dispose();
        _error.Dispose();
    }

    private string At(string name) => Path.Combine(_f.Root, name);

    private async Task<(int Exit, string Output)> Run(params string[] args)
    {
        _output.GetStringBuilder().Clear();
        _error.GetStringBuilder().Clear();
        var context = new CliContext(_output, _error, _f.Clock, new SystemEntropySource())
        {
            Environment = name => name == "POB_CHAIN_KEY" ? _chain.KeyText : null,
        };
        var exit = await PobApp.RunAsync([.. args, "--rpc", _chain.Rpc.AbsoluteUri], context);
        return (exit, _output.ToString());
    }

    private async Task<string> Succeed(params string[] args)
    {
        var (exit, output) = await Run(args);
        exit.ShouldBe(0, _error.ToString());
        return output;
    }

    private async Task<string> SetUpAsync()
    {
        var registry = RegistryLine().Match(await Succeed("chain", "deploy")).Groups[1].Value;
        _f.Publish(PublisherFixture.DayOne);
        await Succeed("chain", "register-bank", "--registry", registry, "--bank-key", At("bank.private.pem"), "--jwks-url", "https://bank.example/jwks.json");
        await Succeed(Approve(registry));
        await Succeed("chain", "register-program", "--registry", registry, "--program", _f.ConfigPath, "--bank-approval", At("approval.json"));
        return registry;
    }

    private string[] Approve(string registry, string? poster = null) =>
    [
        "chain", "approve-program", "--registry", registry, "--public-dir", _f.Folders.PublicOut, "--program", PublisherFixture.ProgramId,
        "--poster", poster ?? _chain.Address, "--bank-key", At("bank.private.pem"), "--out", At("approval.json"),
    ];

    private string[] Post(string registry) =>
    [
        "chain", "post", "--registry", registry, "--statement", Path.Combine(_f.ProgramFolder, "statements", "0.jws"),
        "--fintech-jwks", Path.Combine(_f.ProgramFolder, "keys", "fintech.jwks.json"), "--bank-jwks", Path.Combine(_f.ProgramFolder, "keys", "bank.jwks.json"),
    ];

    private string[] Verify(string registry, params string[] more) =>
        ["verify", "onchain", "--program", PublisherFixture.ProgramId, "--public-dir", _f.Folders.PublicOut, "--registry", registry, .. more];

    [Fact]
    public async Task The_whole_chain_flow_works_from_the_command_line()
    {
        var registry = await SetUpAsync();
        (await Succeed(Post(registry))).ShouldContain("Posted acme-pay-checking day 0 with status PASS");

        var report = await Succeed(Verify(registry));
        report.ShouldContain("PASS     chain.statement_match");
        report.ShouldContain("PENDING  chain.finality");
        report.ShouldContain("Status:  PASS");

        var (exit, _) = await Run(Post(registry));
        exit.ShouldBe(3);
        _error.ToString().ShouldContain("BadSequence");

        await File.WriteAllTextAsync(At("escrow.private.pem"), _f.EscrowKey.ExportPkcs8PrivateKeyPem(), TestContext.Current.CancellationToken);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(At("escrow.private.pem"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        var recovery = await Succeed(
            "escrow", "open", "--bundle", Path.Combine(_f.Folders.EscrowOut, PublisherFixture.ProgramId, "0.escrow.json"), "--key", At("escrow.private.pem"),
            "--public-dir", _f.Folders.PublicOut, "--out", At("restored"), "--registry", registry);
        recovery.ShouldContain("PASS     chain.statement_match");
        recovery.ShouldContain("Restored 3 balances");

        var proof = Directory.GetFiles(Path.Combine(_f.Folders.ProofsOut, PublisherFixture.ProgramId, "0"), $"{Hex.Encode(TreeHash.Account(PublisherFixture.ProgramId, "cus_000001"))}.json").Single();
        var customer = await Succeed("verify", "proof", "--proof", proof, "--customer-ref", "cus_000001", "--public-dir", _f.Folders.PublicOut, "--registry", registry);
        customer.ShouldContain("PASS     chain.statement_match");
        customer.ShouldNotContain("Note:");
    }

    [Fact]
    public async Task A_key_file_can_be_used_instead_of_the_environment()
    {
        await File.WriteAllTextAsync(At("chain.key"), _chain.KeyText, TestContext.Current.CancellationToken);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(At("chain.key"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        (await Succeed("chain", "deploy", "--key", At("chain.key"))).ShouldContain("Chain:     31337");
    }

    [Fact]
    public async Task An_approval_for_another_poster_is_refused()
    {
        var registry = RegistryLine().Match(await Succeed("chain", "deploy")).Groups[1].Value;
        _f.Publish(PublisherFixture.DayOne);
        await Succeed("chain", "register-bank", "--registry", registry, "--bank-key", At("bank.private.pem"), "--jwks-url", "https://bank.example/jwks.json");
        await Succeed(Approve(registry, "0x" + new string('1', 40)));
        (await Run("chain", "register-program", "--registry", registry, "--program", _f.ConfigPath, "--bank-approval", At("approval.json"))).Exit.ShouldBe(3);
        _error.ToString().ShouldContain("chain.program");
        // An approval file is never overwritten.
        (await Run(Approve(registry))).Exit.ShouldBe(70);
    }

    [Fact]
    public async Task Tampered_statements_are_not_posted()
    {
        var registry = await SetUpAsync();
        var path = Path.Combine(_f.ProgramFolder, "statements", "0.jws");
        await File.WriteAllTextAsync(path, (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken))[..^6] + "AAAAAA", TestContext.Current.CancellationToken);
        (await Run(Post(registry))).Exit.ShouldBe(3);
        _error.ToString().ShouldContain("jws.signature");
        (await Run(Verify(registry))).Exit.ShouldBe(0);
    }

    [Fact]
    public async Task Verification_exit_code_follows_the_report()
    {
        var registry = RegistryLine().Match(await Succeed("chain", "deploy")).Groups[1].Value;
        _f.Publish(PublisherFixture.DayOne);
        var (exit, output) = await Run(Verify(registry));
        exit.ShouldBe(3);
        output.ShouldContain("FAIL     chain.program");
    }

    [Fact]
    public async Task Bad_options_are_reported()
    {
        (await Run(Verify("0x" + new string('1', 40), "--from-seq", "-1"))).Exit.ShouldBe(64);
        (await Run(Verify("not-an-address"))).Exit.ShouldBe(3);
        (await Run("chain", "register-bank", "--registry", "0x" + new string('1', 40), "--bank-key", "x", "--jwks-url", "not absolute")).Exit.ShouldBe(3);
        var context = new CliContext(_output, _error, _f.Clock, new SystemEntropySource()) { Environment = _ => null };
        (await PobApp.RunAsync(["chain", "deploy", "--rpc", _chain.Rpc.AbsoluteUri], context, TestContext.Current.CancellationToken)).ShouldBe(3);
        (await PobApp.RunAsync(["chain", "deploy", "--rpc", "ftp://x"], context, TestContext.Current.CancellationToken)).ShouldBe(3);
    }

    [GeneratedRegex(@"Registry:\s+(0x[0-9a-f]{40})")]
    private static partial Regex RegistryLine();
}
