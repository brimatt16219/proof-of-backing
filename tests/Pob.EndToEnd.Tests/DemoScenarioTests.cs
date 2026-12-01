using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using Pob.Chain.Tests;
using Pob.Cli;
using Pob.Cli.Demo;
using Pob.Core;
using Pob.Core.Crypto;
using Pob.Core.Formats;
using Pob.Core.Reports;
using Pob.Core.Tree;

namespace Pob.EndToEnd.Tests;

/// <summary>Every demo scenario on a local Anvil chain, with its expected result (spec section 11).</summary>
public sealed class DemoScenarioTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pob-demo-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string At(params string[] parts) => Path.Combine([_root, "out", .. parts]);

    private static async Task<(int Exit, string Output, string Error)> RunAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new CliContext(output, error, TimeProvider.System, new SystemEntropySource()) { Environment = _ => null };
        var exit = await PobApp.RunAsync(["demo", "run", .. args], context, Cancel);
        return (exit, output.ToString(), error.ToString());
    }

    /// <summary>Runs a scenario on a fresh chain and returns its summary.</summary>
    private async Task<JsonNode> ScenarioAsync(string name, params string[] more)
    {
        await using var chain = await AnvilChain.StartAsync();
        var (exit, output, error) = await RunAsync(["--scenario", name, "--out", At(), "--customers", "300", "--rpc", chain.Rpc.AbsoluteUri, .. more]);
        exit.ShouldBe(0, output + error);
        output.ShouldContain("Result: as expected");
        var summary = JsonNode.Parse(await File.ReadAllTextAsync(At("summary.json"), Cancel))!;
        summary["expectations"]!.AsArray().ShouldAllBe(e => e!["met"]!.GetValue<bool>());
        summary["posted_onchain"]!.GetValue<bool>().ShouldBeTrue();
        File.Exists(At("chain.json")).ShouldBeTrue();
        return summary;
    }

    private static JsonNode[] Days(JsonNode summary) => [.. summary["days"]!.AsArray().Select(d => d!)];

    private static string Status(JsonNode day) => day["report_status"]!.GetValue<string>();

    private static bool Accepted(JsonNode day) => day["accepted_onchain"]!.GetValue<bool>();

    private static long Number(JsonNode day, string name) => long.Parse(day[name]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);

    private VerificationReport Report(string name) => VerificationReport.Parse(File.ReadAllBytes(At("reports", name)));

    [Fact]
    public async Task Healthy_passes_every_day()
    {
        var days = Days(await ScenarioAsync("healthy"));
        days.Length.ShouldBe(30);
        days.ShouldAllBe(d => Status(d) == "PASS" && Accepted(d) && Number(d, "shortfall") == 0);
        Report("onchain.json").Status.ShouldBe(ReportStatus.Pass);
        Report("onchain.json").Checks.Single(c => c.Id == "chain.finality").Outcome.ShouldBe(CheckOutcome.Pass);
        Report("log.json").Checks.ShouldContain(c => c.Id == "log.witness_quorum" && c.Outcome == CheckOutcome.Pass);
    }

    [Fact]
    public async Task Synapse_drift_fails_on_day_10_with_the_exact_shortfall()
    {
        var summary = await ScenarioAsync("synapse-drift", "--days", "14");
        var days = Days(summary);
        days.Take(9).ShouldAllBe(d => Status(d) == "PASS" && Number(d, "shortfall") == 0);
        days.Skip(9).ShouldAllBe(d => Status(d) == "FAIL" && Accepted(d));
        summary["details"]!["first_fail_day"]!.GetValue<int>().ShouldBe(10);

        // Customers are owed exactly this much more than the bank holds.
        var tenth = days[9];
        Number(tenth, "shortfall").ShouldBe(Number(tenth, "liabilities") - Number(tenth, "adjusted_cash"));
        Number(tenth, "shortfall").ShouldBe(long.Parse(summary["details"]!["unbacked_on_first_day"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture));
        var gaps = days.Skip(9).Select(d => Number(d, "shortfall")).ToArray();
        gaps.ShouldBe(gaps.Distinct().Order());
        Report("onchain.json").Status.ShouldBe(ReportStatus.Fail);
    }

    [Fact]
    public async Task Omission_is_caught_by_the_customer()
    {
        var summary = await ScenarioAsync("omission");
        Days(summary).ShouldAllBe(d => Status(d) == "PASS" && Accepted(d));
        var report = Report("omitted-customer.json");
        report.Status.ShouldBe(ReportStatus.Invalid);
        report.Checks.Single(c => c.Outcome == CheckOutcome.Fail).Id.ShouldBe("proof.root_match");
        var table = summary["details"]!["detection"]!.AsArray();
        table.Single(r => r!["omitted_customers"]!.GetValue<int>() == 10 && r["checker_rate"]!.GetValue<double>() == 0.05)!["detection_probability"]!
            .GetValue<double>().ShouldBe(0.401263);
    }

    [Fact]
    public async Task Split_view_is_refused_by_the_witness_and_the_contract()
    {
        await ScenarioAsync("split-view", "--days", "4");
        Report("second-view-log.json").Checks.ShouldContain(c => c.Id == "log.witness_quorum" && c.Outcome == CheckOutcome.Fail);
        Report("second-view-onchain.json").Checks.ShouldContain(c => c.Id == "chain.statement_match" && c.Outcome == CheckOutcome.Fail);
        ForkEvidence.Parse(await File.ReadAllBytesAsync(At("evidence", "fork.json"), Cancel)).Seq.ShouldBe(3);
        var posts = JsonNode.Parse(await File.ReadAllTextAsync(At("chain.json"), Cancel))!["posts"]!.AsArray();
        posts[^1]!["refusal"]!.GetValue<string>().ShouldContain("BadSequence");
    }

    [Fact]
    public async Task Reconciling_abuse_warns_on_the_first_day_over_the_limit()
    {
        var days = Days(await ScenarioAsync("reconciling-abuse", "--days", "12"));
        days.Take(9).ShouldAllBe(d => Status(d) == "PASS");
        days.Skip(9).ShouldAllBe(d => Status(d) == "WARN" && Accepted(d));
        days[9]["reconciling_bps"]!.GetValue<int>().ShouldBeGreaterThan(Policy.Default.MaxReconcilingBps);
    }

    [Fact]
    public async Task Stale_attestations_are_invalid_and_refused_onchain()
    {
        var days = Days(await ScenarioAsync("stale", "--days", "3"));
        days.Select(Status).ShouldBe(["PASS", "PASS", "INVALID"]);
        days.Select(Accepted).ShouldBe([true, true, false]);
    }

    [Fact]
    public async Task Escrow_recovery_restores_every_balance()
    {
        var summary = await ScenarioAsync("escrow-recovery");
        Days(summary).Length.ShouldBe(20);
        summary["details"]!["restored_balances"]!.GetValue<int>().ShouldBe(300);
        LedgerCsv.Parse(await File.ReadAllBytesAsync(At("private", "restored", "ledger.csv"), Cancel)).Count.ShouldBe(300);
        Report("recovery.json").Checks.ShouldContain(c => c.Id == "chain.statement_match" && c.Outcome == CheckOutcome.Pass);
    }

    [Fact]
    public async Task Runs_with_the_same_seed_are_equal()
    {
        async Task<string[]> Run(string folder, params string[] more)
        {
            (await RunAsync(["--scenario", "synapse-drift", "--days", "11", "--customers", "50", "--no-chain", "--out", Path.Combine(_root, folder), .. more])).Exit.ShouldBe(0);
            return
            [
                await File.ReadAllTextAsync(Path.Combine(_root, folder, "summary.json"), Cancel),
                await File.ReadAllTextAsync(Path.Combine(_root, folder, "summary.md"), Cancel),
                await File.ReadAllTextAsync(Path.Combine(_root, folder, "public", "programs", "acme-pay-checking", "keys", "fintech.jwks.json"), Cancel),
            ];
        }

        var first = await Run("a");
        (await Run("b")).ShouldBe(first);
        (await Run("c", "--seed", "2"))[0].ShouldNotBe(first[0]);
        File.Exists(Path.Combine(_root, "a", "chain.json")).ShouldBeFalse();
    }

    [Fact]
    public async Task Public_folders_hold_no_customer_data()
    {
        (await RunAsync("--scenario", "healthy", "--days", "2", "--customers", "50", "--no-chain", "--out", At())).Exit.ShouldBe(0);
        foreach (var path in Directory.GetFiles(At("public"), "*", SearchOption.AllDirectories))
        {
            var text = await File.ReadAllTextAsync(path, Cancel);
            var decoded = text.Split('.').Select(p => Base64UrlStrict.TryDecode(p, out var bytes) ? System.Text.Encoding.UTF8.GetString(bytes) : p);
            decoded.Append(text).ShouldAllBe(t => !t.Contains("cus_", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task The_files_work_with_the_other_commands()
    {
        var summary = await ScenarioAsync("healthy", "--days", "2");
        var customer = summary["sample_customers"]![0]!.GetValue<string>();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var clock = new FakeTimeProvider(DemoWorld.CheckTime(2));
        var context = new CliContext(output, error, clock, new SystemEntropySource());
        Task<int> Run(params string[] args) => PobApp.RunAsync(args, context, Cancel);

        var account = Hex.Encode(TreeHash.Account(DemoWorld.ProgramId, customer));
        (await Run("verify", "proof", "--proof", At("private", "proofs", DemoWorld.ProgramId, "1", $"{account}.json"), "--customer-ref", customer, "--public-dir", At("public")))
            .ShouldBe(0, output.ToString() + error);
        (await Run("verify", "log", "--program", DemoWorld.ProgramId, "--public-dir", At("public"))).ShouldBe(0, output.ToString() + error);
        (await Run("audit", "--escrow", At("private", "escrow", DemoWorld.ProgramId, "1.escrow.json"), "--key", At("private", "escrow.private.pem"), "--public-dir", At("public")))
            .ShouldBe(0, output.ToString() + error);
        var config = DemoApp.DemoConfig.Load(At("private", "demo-app.json"));
        config.Registry.ShouldNotBeNull();
        Directory.Exists(config.PublicDir).ShouldBeTrue();
    }

    [Fact]
    public async Task Options_are_checked()
    {
        (await RunAsync("--scenario", "unknown", "--out", At())).Exit.ShouldBe(64);
        (await RunAsync("--scenario", "synapse-drift", "--days", "9", "--out", At())).Exit.ShouldBe(64);
        (await RunAsync("--scenario", "healthy", "--customers", "2", "--out", At())).Exit.ShouldBe(64);
        (await RunAsync("--scenario", "healthy", "--no-chain", "--rpc", "http://127.0.0.1:1", "--out", At())).Exit.ShouldBe(64);
        (await RunAsync("--scenario", "healthy", "--rpc", "http://127.0.0.1:1", "--out", At())).Exit.ShouldBe(3);
        Directory.CreateDirectory(At());
        await File.WriteAllTextAsync(At("x"), "x", Cancel);
        var full = await RunAsync("--scenario", "healthy", "--no-chain", "--out", At());
        full.Exit.ShouldBe(3);
        full.Error.ShouldContain("publish.exists");
    }

    [Fact]
    public async Task Other_chains_are_refused_and_testnets_need_a_key()
    {
        await using (var other = await AnvilChain.StartAsync(chainId: 1, hardfork: null))
        {
            var refused = await RunAsync("--scenario", "healthy", "--out", At(), "--rpc", other.Rpc.AbsoluteUri);
            refused.Exit.ShouldBe(3);
        }
        await using var sepolia = await AnvilChain.StartAsync(Chain.ChainConnection.BaseSepolia, hardfork: null);
        var keyless = await RunAsync("--scenario", "healthy", "--out", At(), "--rpc", sepolia.Rpc.AbsoluteUri);
        keyless.Exit.ShouldBe(3);
        keyless.Error.ShouldContain("POB_CHAIN_KEY");
    }

    [Fact]
    public void Business_days_skip_weekends()
    {
        DemoWorld.Cutoff(1).Text.ShouldBe("2026-01-05T23:59:59-05:00");
        DemoWorld.Cutoff(5).Text.ShouldBe("2026-01-09T23:59:59-05:00");
        DemoWorld.Cutoff(6).Text.ShouldBe("2026-01-12T23:59:59-05:00");
        DemoWorld.Cutoff(30).Text.ShouldBe("2026-02-13T23:59:59-05:00");
    }
}
