using System.CommandLine;
using System.Globalization;
using System.Text;
using Pob.Chain;
using Pob.Cli.Demo;
using Pob.Cli.Vectors;
using Pob.Core;
using Pob.Core.Reconciliation;
using Pob.Publisher;

namespace Pob.Cli;

/// <summary><c>pob demo</c>: multi-day scenarios with fictional parties.</summary>
internal static class DemoCommands
{
    private const string DefaultRpc = "http://127.0.0.1:8545";
    private const int DefaultCustomers = 50_000;
    private const int MaxDays = 365;

    public static Command Build(CliContext context) => new("demo", "Runs scenarios with a fictional fintech, bank, witness and escrow agent.")
    {
        Run(context),
    };

    private static Command Run(CliContext context)
    {
        var name = Options.Required("--scenario", $"One of: {string.Join(", ", DemoRunner.All.Select(s => s.Name))}.");
        name.AcceptOnlyFromAmong([.. DemoRunner.All.Select(s => s.Name)]);
        var output = Options.Required("--out", "A new folder for everything the scenario produces.");
        var days = new Option<int?>("--days") { Description = "How many business days to run. Every scenario has its own default." };
        Options.AddRange(days, 1, MaxDays);
        var customers = new Option<int?>("--customers") { Description = $"How many customers there are. The default is {DefaultCustomers}." };
        Options.AddRange(customers, 3, 1_000_000);
        var seed = new Option<int?>("--seed") { Description = "The seed of all ledgers, secrets and demo keys. The default is 1." };
        Options.AddRange(seed, 0, int.MaxValue);
        var rpc = new Option<string?>("--rpc") { Description = $"The chain to post to: a local Anvil chain or Base Sepolia. The default is {DefaultRpc}." };
        var key = Options.ChainKeyFile();
        var noChain = new Option<bool>("--no-chain") { Description = "Do not post anything." };
        var command = new Command("run", "Runs a scenario day by day, posts every statement and checks that the expected result was reached.")
        {
            name, output, days, customers, seed, rpc, key, noChain,
        };
        command.Validators.Add(result =>
        {
            if (result.GetValue(noChain) && result.GetValue(rpc) is not null)
            {
                result.AddError("--no-chain and --rpc cannot be used together.");
            }
            if (result.GetValue(days) is { } count && DemoRunner.All.FirstOrDefault(s => s.Name == result.GetValue(name)) is { } chosen && count < chosen.MinDays)
            {
                result.AddError($"{chosen.Name} needs at least {chosen.MinDays} days.");
            }
        });
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, parse, async o =>
        {
            var scenario = DemoRunner.All.Single(s => s.Name == parse.GetValue(name));
            var root = Path.GetFullPath(parse.GetRequiredValue(output));
            if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            {
                throw new PobException(ErrorCodes.PublishExists, $"{root} is not empty. Existing files are never overwritten.");
            }
            var count = parse.GetValue(customers) ?? DefaultCustomers;
            var seedValue = (ulong)(parse.GetValue(seed) ?? 1);
            using var world = new DemoWorld(root, count, seedValue);
            var chain = parse.GetValue(noChain)
                ? null
                : await DemoChain.StartAsync(
                    Options.RpcUri(parse.GetValue(rpc) ?? DefaultRpc), () => ChainKey.Load(parse.GetValue(key), context.Environment), world, cancel).ConfigureAwait(false);

            o.Line($"{scenario.Name}: {scenario.Story}");
            var runner = new DemoRunner(scenario, world, chain, parse.GetValue(days) ?? scenario.DefaultDays, o.Line);
            await runner.RunAsync(cancel).ConfigureAwait(false);

            SafeFiles.Create(Path.Combine(root, "summary.json"), VectorCase.Pretty(runner.Summary(count, seedValue)));
            SafeFiles.Create(Path.Combine(root, "summary.md"), Encoding.UTF8.GetBytes(Table(scenario, runner)));
            world.WriteHelpers(chain?.Rpc.AbsoluteUri, chain?.Reader.Registry.Text);
            if (chain is not null)
            {
                SafeFiles.Create(Path.Combine(root, "chain.json"), VectorCase.Pretty(chain.ToJson()));
            }
            var asExpected = runner.Expectations.All(e => e.Met);
            o.Set("scenario", scenario.Name);
            o.Set("days", runner.Days.Count);
            o.Set("expectations", runner.Expectations.Count);
            o.Set("as_expected", asExpected);
            o.Field("out", "Files:  ", root);
            o.Line($"Result: {(asExpected ? "as expected" : "NOT as expected")}");
            return asExpected ? ExitCodes.Pass : ExitCodes.Invalid;
        }));
        return command;
    }

    /// <summary>A day-by-day table for people.</summary>
    private static string Table(DemoScenario scenario, DemoRunner runner)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"# {scenario.Name}\n\n{scenario.Story}\n\nAll parties and balances are invented. Amounts are in minor units.\n\n");
        sb.Append("| Day | As of | Status | Coverage (bps) | Liabilities | Adjusted cash | Shortfall |\n| --- | --- | --- | --- | --- | --- | --- |\n");
        foreach (var day in runner.Days)
        {
            var r = day.Built.Statement.Reconciliation;
            var shortfall = Reconciler.Shortfall(r);
            sb.Append(CultureInfo.InvariantCulture, $"| {day.Number} | {day.Built.Statement.AsOf.Text[..10]} | {day.Report.Status.ToString().ToUpperInvariant()} | {r.CoverageBps} | {r.Liabilities} | {r.AdjustedCash} | {shortfall} |\n");
        }
        sb.Append("\n| Expected | Reached |\n| --- | --- |\n");
        foreach (var e in runner.Expectations)
        {
            sb.Append(CultureInfo.InvariantCulture, $"| {e.Text} | {(e.Met ? "yes" : "no")} |\n");
        }
        return sb.ToString();
    }
}
