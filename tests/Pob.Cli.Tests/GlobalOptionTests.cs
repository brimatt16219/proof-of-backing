using System.CommandLine;
using System.Text.Json.Nodes;
using Pob.Core.Crypto;
using Pob.Core.Reports;
using Pob.Publisher.Tests;

namespace Pob.Cli.Tests;

/// <summary>The command tree, the options every command takes, and the exit codes.</summary>
public sealed class GlobalOptionTests : IDisposable
{
    /// <summary>Every command in spec section 10 that exists so far.</summary>
    private static readonly string[] Commands =
    [
        "audit", "bank-sim serve", "chain approve-program", "chain deploy", "chain post", "chain register-bank", "chain register-program", "demo run",
        "escrow open", "keys generate", "program init", "publish", "vectors check", "vectors generate", "verify log", "verify onchain", "verify proof", "verify statement",
        "witness check-evidence", "witness cosign",
    ];

    private readonly PublisherFixture _f = new();
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();
    private readonly List<ConsoleColor?> _colors = [];
    private readonly Dictionary<string, string> _environment = [];
    private bool _terminal;

    public void Dispose()
    {
        _f.Dispose();
        _output.Dispose();
        _error.Dispose();
    }

    private string At(string name) => Path.Combine(_f.Root, name);

    private async Task<(int Exit, string Output, string Error)> Run(params string[] args)
    {
        _output.GetStringBuilder().Clear();
        _error.GetStringBuilder().Clear();
        var context = new CliContext(_output, _error, _f.Clock, new SystemEntropySource())
        {
            Environment = _environment.GetValueOrDefault,
            SetColor = _terminal ? _colors.Add : null,
        };
        var exit = await PobApp.RunAsync(args, context, TestContext.Current.CancellationToken);
        return (exit, _output.ToString(), _error.ToString());
    }

    private string[] Statement(params string[] more) => ["verify", "statement", "--statement", Path.Combine(_f.ProgramFolder, "statements", "0.jws"), .. more];

    private static IEnumerable<string> Leaves(Command command, string path) =>
        command.Subcommands.Count == 0 ? [path] : command.Subcommands.SelectMany(c => Leaves(c, $"{path} {c.Name}".Trim()));

    [Fact]
    public void The_command_tree_is_the_documented_one()
    {
        Leaves(PobApp.BuildRoot(CliContext.Create(_output, _error)), string.Empty).Order(StringComparer.Ordinal).ShouldBe(Commands);
    }

    [Fact]
    public async Task Every_command_has_help_and_reports_missing_options()
    {
        foreach (var command in Commands)
        {
            var words = command.Split(' ');
            var help = await Run([.. words, "--help"]);
            help.Exit.ShouldBe(0, command);
            help.Output.ShouldContain("--json");
            var missing = await Run(words);
            missing.Exit.ShouldBe(64, command);
            missing.Error.ShouldStartWith("error usage: ");
            missing.Output.ShouldBeEmpty();
        }
    }

    [Theory]
    [InlineData]
    [InlineData("verify")]
    [InlineData("chain")]
    [InlineData("unknown")]
    [InlineData("verify", "log", "--no-such-option")]
    public async Task Incomplete_or_unknown_commands_are_usage_errors(params string[] args)
    {
        (await Run(args)).Exit.ShouldBe(64);
    }

    [Fact]
    public async Task Json_output_is_one_object_with_the_report()
    {
        _f.Publish(PublisherFixture.DayOne);
        var (exit, output, _) = await Run(Statement("--json"));
        exit.ShouldBe(0);
        output.Trim().ShouldNotContain("\n");
        var json = JsonNode.Parse(output)!.AsObject();
        json["exit_code"]!.GetValue<int>().ShouldBe(0);
        VerificationReport.Parse(Core.Json.CanonicalJson.Serialize(json["report"]!)).Status.ShouldBe(ReportStatus.Pass);
    }

    [Fact]
    public async Task Json_output_names_errors()
    {
        var missing = await Run(Statement("--json"));
        missing.Exit.ShouldBe(64);
        JsonNode.Parse(missing.Output)!["error"]!["code"]!.GetValue<string>().ShouldBe("usage");

        var usage = await Run("verify", "--json");
        usage.Exit.ShouldBe(64);
        JsonNode.Parse(usage.Output)!["exit_code"]!.GetValue<int>().ShouldBe(64);

        await File.WriteAllTextAsync(At("bad.json"), "{}", TestContext.Current.CancellationToken);
        var invalid = await Run("witness", "check-evidence", "--evidence", At("bad.json"), "--fintech-jwks", At("bank.jwks.json"), "--json");
        invalid.Exit.ShouldBe(3);
        JsonNode.Parse(invalid.Output)!["error"]!["code"]!.GetValue<string>().ShouldBe("format.schema");
        invalid.Error.ShouldStartWith("error format.schema: ");
    }

    [Fact]
    public async Task Quiet_prints_nothing_but_errors()
    {
        _f.Publish(PublisherFixture.DayOne, ledger: [new("cus_000001", 500000)]);
        (await Run(Statement("--quiet"))).ShouldBe((2, string.Empty, string.Empty));
        (await Run(Statement("--quiet", "--json"))).Output.ShouldContain("\"exit_code\":2");
        var missing = await Run("verify", "statement", "--statement", At("none.jws"), "--quiet");
        missing.Output.ShouldBeEmpty();
        missing.Error.ShouldStartWith("error usage: ");
    }

    [Fact]
    public async Task Colors_are_used_only_on_a_terminal_that_wants_them()
    {
        _f.Publish(PublisherFixture.DayOne, ledger: [new("cus_000001", 435043)]);
        var plain = (await Run(Statement())).Output;
        _terminal = true;
        (await Run(Statement("--no-color"))).Output.ShouldBe(plain);
        (await Run(Statement("--quiet"))).Exit.ShouldBe(1);
        (await Run(Statement("--json"))).Exit.ShouldBe(1);
        _environment["NO_COLOR"] = "1";
        await Run(Statement());
        _colors.ShouldBeEmpty();

        _environment.Clear();
        (await Run(Statement())).Output.ShouldBe(plain);
        _colors.ShouldContain(ConsoleColor.Green);
        _colors.ShouldContain(ConsoleColor.Yellow);
        _colors[^1].ShouldBeNull();
        _colors.Clear();
        await Run(Statement("--warn-floor-bps", "10000"));
        _colors.ShouldContain(ConsoleColor.Red);
    }

    [Fact]
    public async Task Unreadable_files_are_internal_errors()
    {
        // A folder is not a readable file on any platform.
        var (exit, _, error) = await Run("witness", "check-evidence", "--evidence", _f.Root, "--fintech-jwks", At("bank.jwks.json"));
        exit.ShouldBe(70);
        error.ShouldStartWith("error internal: ");
    }

    [Fact]
    public async Task Unexpected_failures_are_internal_errors()
    {
        _f.Publish(PublisherFixture.DayOne);
        _environment["NO_COLOR"] = "1";
        var broken = new CliContext(_output, _error, _f.Clock, new SystemEntropySource()) { Environment = _ => throw new InvalidOperationException("broken"), SetColor = _ => { } };
        (await PobApp.RunAsync(Statement("--json"), broken, TestContext.Current.CancellationToken)).ShouldBe(70);
        JsonNode.Parse(_output.ToString())!["error"]!["code"]!.GetValue<string>().ShouldBe("internal");
        _error.ToString().ShouldContain("broken");
    }

    [Fact]
    public async Task Canceled_commands_are_internal_errors()
    {
        _f.Publish(PublisherFixture.DayOne);
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        (await PobApp.RunAsync(Statement(), new CliContext(_output, _error, _f.Clock, new SystemEntropySource()), canceled.Token)).ShouldBe(70);
    }
}
