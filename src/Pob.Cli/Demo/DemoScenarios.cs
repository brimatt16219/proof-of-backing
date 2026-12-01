using System.Globalization;
using System.Text.Json.Nodes;
using Pob.Core;
using Pob.Core.Compact;
using Pob.Core.Escrow;
using Pob.Core.Formats;
using Pob.Core.Log;
using Pob.Core.Reconciliation;
using Pob.Core.Reports;
using Pob.Core.Tree;
using Pob.Publisher;
using Pob.Verifier;

namespace Pob.Cli.Demo;

/// <summary>A scenario that can be run.</summary>
/// <param name="Name">The name.</param>
/// <param name="DefaultDays">How many days it runs by default.</param>
/// <param name="MinDays">The fewest days that still show what happens.</param>
/// <param name="Story">What happens.</param>
internal sealed record DemoScenario(string Name, int DefaultDays, int MinDays, string Story);

/// <summary>What a run should show, and whether it did.</summary>
/// <param name="Text">The expectation.</param>
/// <param name="Met">True when the run showed it.</param>
internal sealed record DemoExpectation(string Text, bool Met);

/// <summary>Runs the scenarios of spec section 11.</summary>
internal sealed class DemoRunner(DemoScenario scenario, DemoWorld world, DemoChain? chain, int days, Action<string> print)
{
    /// <summary>The day on which something goes wrong, where nothing else is said.</summary>
    public const int FaultDay = 10;

    private readonly List<DemoDay> _days = [];
    private readonly List<DemoExpectation> _expectations = [];
    private readonly JsonObject _extra = [];

    public static IReadOnlyList<DemoScenario> All { get; } =
    [
        new("healthy", 30, 1, "Normal days with normal timing items."),
        new("synapse-drift", 30, FaultDay, "From day 10 the sub-ledger credits customers for money that never reached the bank."),
        new("omission", 10, FaultDay, "On day 10 one customer is silently left out, and their money is gone."),
        new("split-view", 10, 2, "On the last day two different statements are signed for the same day."),
        new("reconciling-abuse", 15, FaultDay, "From day 10 missing cash is called a timing difference."),
        new("stale", 10, 2, "On the last day the bank signs the wrong date."),
        new("escrow-recovery", 20, 1, "The fintech disappears after the last day, and the trustee restores the ledger."),
    ];

    /// <summary>The days that were run.</summary>
    public IReadOnlyList<DemoDay> Days => _days;

    /// <summary>What the run showed.</summary>
    public IReadOnlyList<DemoExpectation> Expectations => _expectations;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        Task run = scenario.Name switch
        {
            "healthy" => HealthyAsync(cancellationToken),
            "synapse-drift" => SynapseDriftAsync(cancellationToken),
            "omission" => OmissionAsync(cancellationToken),
            "split-view" => SplitViewAsync(cancellationToken),
            "reconciling-abuse" => ReconcilingAbuseAsync(cancellationToken),
            "stale" => StaleAsync(cancellationToken),
            _ => EscrowRecoveryAsync(cancellationToken),
        };
        await run.ConfigureAwait(false);
    }

    /// <summary>The result. It is the same for every run with the same seed, apart from what covers signatures.</summary>
    public JsonObject Summary(int customers, ulong seed) => new()
    {
        ["scenario"] = scenario.Name,
        ["story"] = scenario.Story,
        ["customers"] = customers,
        ["seed"] = seed.ToString(CultureInfo.InvariantCulture),
        ["program_id"] = DemoWorld.ProgramId,
        ["posted_onchain"] = chain is not null,
        ["sample_customers"] = new JsonArray([.. world.Samples.Select(s => JsonValue.Create(s))]),
        ["days"] = new JsonArray([.. _days.Select(DayJson)]),
        ["expectations"] = new JsonArray([.. _expectations.Select(e => new JsonObject { ["text"] = e.Text, ["met"] = e.Met })]),
        ["details"] = _extra.DeepClone(),
    };

    private async Task HealthyAsync(CancellationToken cancel)
    {
        await RunDaysAsync(days, _ => new DayFaults(), cancel).ConfigureAwait(false);
        Expect("PASS every day", _days.All(d => d.Report.Status == ReportStatus.Pass));
        await ExpectPublicRecordAsync(ReportStatus.Pass, cancel).ConfigureAwait(false);
        await ExpectSamplesAsync(ReportStatus.Pass, cancel).ConfigureAwait(false);
    }

    private async Task SynapseDriftAsync(CancellationToken cancel)
    {
        // Half a percent of what customers are owed on day 10, and a growing amount after that.
        long credited = 0;
        long firstCredit = 0;
        await RunDaysAsync(days, day =>
        {
            if (day < FaultDay)
            {
                return new DayFaults();
            }
            var credit = (world.TotalOwed / 200) + ((day - FaultDay) * 10_000L);
            credited += credit;
            firstCredit = day == FaultDay ? credit : firstCredit;
            return new DayFaults { UnbackedCredits = credit };
        }, cancel).ConfigureAwait(false);

        var first = _days[FaultDay - 1];
        Expect("PASS on every day before the drift", _days.Take(FaultDay - 1).All(d => d.Report.Status == ReportStatus.Pass));
        Expect("FAIL on the first day of the drift and on every later day", _days.Skip(FaultDay - 1).All(d => d.Report.Status == ReportStatus.Fail));
        var shortfalls = _days.Skip(FaultDay - 1).Select(d => Shortfall(d)).ToArray();
        Expect("The shortfall on day 10 is exactly the money that never arrived", shortfalls[0] == new Amount((ulong)firstCredit));
        Expect("The shortfall on the last day is exactly the money that never arrived", shortfalls[^1] == new Amount((ulong)credited));
        Expect("The gap grows every day", shortfalls.Zip(shortfalls.Skip(1)).All(p => p.Second > p.First));
        _extra["first_fail_day"] = first.Number;
        _extra["unbacked_on_first_day"] = firstCredit.ToString(CultureInfo.InvariantCulture);
        _extra["first_shortfall"] = Shortfall(first).ToString();
        _extra["last_shortfall"] = shortfalls[^1].ToString();
        ExpectOnchainStatus(first, StatementStatus.Fail);
        await ExpectPublicRecordAsync(ReportStatus.Fail, cancel).ConfigureAwait(false);
        await ExpectSamplesAsync(ReportStatus.Fail, cancel).ConfigureAwait(false);
    }

    private async Task OmissionAsync(CancellationToken cancel)
    {
        var omitted = DemoWorld.Ref(1);
        await RunDaysAsync(days, day => day < FaultDay ? new DayFaults() : new DayFaults { Omitted = omitted }, cancel).ConfigureAwait(false);
        Expect("The statement alone still passes", _days.All(d => d.Report.Status == ReportStatus.Pass));

        // The fintech shows the customer somebody else's leaf with the customer's account in it.
        var day = _days[^1].Built;
        var other = day.Prove(DemoWorld.Ref(2));
        var forged = other with { Path = other.Path with { Account = TreeHash.Account(DemoWorld.ProgramId, omitted) } };
        var report = await VerifyProofAsync(forged, omitted, cancel).ConfigureAwait(false);
        Save("reports/omitted-customer.json", report.ToCanonicalJson());
        Expect("The omitted customer's verification fails", report.Status == ReportStatus.Invalid);
        Expect("The other customers' verification passes", (await VerifySampleAsync(DemoWorld.Ref(2), cancel).ConfigureAwait(false)).Status == ReportStatus.Pass);
        _extra["omitted_customer"] = omitted;
        _extra["detection"] = DetectionTable();
    }

    private async Task SplitViewAsync(CancellationToken cancel)
    {
        await RunDaysAsync(days - 1, _ => new DayFaults(), cancel).ConfigureAwait(false);
        var secondOut = Path.Combine(world.Root, "public-second-view");
        CopyFolder(world.PublicOut, secondOut);
        var first = await RunDayAsync(days, new DayFaults(), cancel).ConfigureAwait(false);
        var second = world.BuildSecondView(first.Built, secondOut);

        var now = DemoWorld.CheckTime(days);
        Expect("Each statement alone looks fine", StatementVerifier.Verify(second.StatementJws, world.Files, new VerifySettings(now)).Status == ReportStatus.Pass);
        var refusal = await world.CosignAsync(secondOut, cancel).ConfigureAwait(false);
        Expect("The witness refuses the second one", refusal is not null);
        var evidence = Path.Combine(world.Root, "evidence", "fork.json");
        Expect(
            "The witness wrote fork evidence that anyone can check",
            File.Exists(evidence) && ForkEvidenceCheck.Check(ForkEvidence.Parse(await File.ReadAllBytesAsync(evidence, cancel).ConfigureAwait(false)), world.Files.FintechKeys) is null);
        var log = await new LogVerifier(DemoWorld.Source(secondOut)).VerifyAsync(DemoWorld.ProgramId, 0, null, null, new VerifySettings(now), cancel).ConfigureAwait(false);
        Save("reports/second-view-log.json", log.ToCanonicalJson());
        Expect("A verifier that is shown the second view reports INVALID", log.Status == ReportStatus.Invalid);
        if (chain is not null)
        {
            var post = await chain.PostAsync(second.Statement, cancel).ConfigureAwait(false);
            Expect("The contract refuses the second one", post.Refusal is not null);
            var onchain = await new OnchainVerifier(DemoWorld.Source(secondOut), chain.Reader).VerifyAsync(DemoWorld.ProgramId, 0, now, cancel).ConfigureAwait(false);
            Save("reports/second-view-onchain.json", onchain.ToCanonicalJson());
            Expect("The second view does not match the chain", onchain.Status == ReportStatus.Invalid);
        }
        await ExpectPublicRecordAsync(ReportStatus.Pass, cancel).ConfigureAwait(false);
    }

    private async Task ReconcilingAbuseAsync(CancellationToken cancel)
    {
        // One percent of liabilities is twice the item limit.
        await RunDaysAsync(days, day => day < FaultDay ? new DayFaults() : new DayFaults { FalseItem = world.TotalOwed / 100 }, cancel).ConfigureAwait(false);
        Expect("PASS on every day before the abuse", _days.Take(FaultDay - 1).All(d => d.Report.Status == ReportStatus.Pass));
        var abused = _days.Skip(FaultDay - 1).ToArray();
        Expect("WARN on the first day over the limit and after it", abused.All(d => d.Report.Status == ReportStatus.Warn));
        Expect("The reason is the size of the items", abused.All(d => d.Report.Checks.Single(c => c.Outcome == CheckOutcome.Warn).Id == "reconcile.limit"));
        ExpectOnchainStatus(abused[0], StatementStatus.Warn);
        await ExpectPublicRecordAsync(ReportStatus.Warn, cancel).ConfigureAwait(false);
    }

    private async Task StaleAsync(CancellationToken cancel)
    {
        await RunDaysAsync(days, day => new DayFaults { WrongDateDays = day == days ? -1 : 0 }, cancel).ConfigureAwait(false);
        Expect("PASS on every day before", _days.SkipLast(1).All(d => d.Report.Status == ReportStatus.Pass));
        Expect("INVALID on the day with the wrong date", _days[^1].Report.Status == ReportStatus.Invalid);
        Expect("The reason is the date", _days[^1].Report.Checks.Any(c => c is { Id: "attestation.freshness", Outcome: CheckOutcome.Fail }));
        if (chain is not null)
        {
            Expect("The contract refuses the day with the wrong date", chain.Posts[^1].Refusal is not null && chain.Posts.SkipLast(1).All(p => p.Refusal is null));
        }
    }

    private async Task EscrowRecoveryAsync(CancellationToken cancel)
    {
        await RunDaysAsync(days, _ => new DayFaults(), cancel).ConfigureAwait(false);
        var bundle = EscrowBundle.Parse(await File.ReadAllBytesAsync(world.EscrowPath(days - 1), cancel).ConfigureAwait(false));
        var recovery = await new EscrowVerifier(DemoWorld.Source(world.PublicOut), new PipeEscrowFormat(), chain?.Reader)
            .OpenAsync(bundle, world.EscrowKey, DemoWorld.CheckTime(days), cancel).ConfigureAwait(false);
        Save("reports/recovery.json", recovery.Report.ToCanonicalJson());
        Expect("The rebuilt root matches", recovery.Report.Checks.Any(c => c is { Id: "escrow.root_match", Outcome: CheckOutcome.Pass }) && recovery.Report.Status == ReportStatus.Pass);
        var restored = recovery.Ledger ?? [];
        Expect("Every balance is restored", restored.SequenceEqual(world.Ledger));
        SafeFiles.Create(Path.Combine(world.PrivateOut, "restored", "ledger.csv"), LedgerCsv.Format(restored), ownerOnly: true);
        _extra["restored_balances"] = restored.Count;
    }

    private async Task RunDaysAsync(int count, Func<int, DayFaults> faults, CancellationToken cancel)
    {
        for (var day = 1; day <= count; day++)
        {
            await RunDayAsync(day, faults(day), cancel).ConfigureAwait(false);
        }
    }

    private async Task<DemoDay> RunDayAsync(int number, DayFaults faults, CancellationToken cancel)
    {
        var day = await world.RunDayAsync(number, faults, cancel).ConfigureAwait(false);
        _days.Add(day);
        Save(string.Create(CultureInfo.InvariantCulture, $"reports/day-{number:D3}.json"), day.Report.ToCanonicalJson());
        var refused = string.Empty;
        if (chain is not null && (await chain.PostAsync(day.Built.Statement, cancel).ConfigureAwait(false)).Refusal is { } reason)
        {
            refused = $", refused onchain: {reason}";
        }
        var status = day.Report.Status.ToString().ToUpperInvariant();
        print(string.Create(CultureInfo.InvariantCulture, $"Day {number,3}  {day.Built.Statement.AsOf.Text[..10]}  {status,-7}  coverage {day.Built.Statement.Reconciliation.CoverageBps} bps  shortfall {Shortfall(day)}{refused}"));
        return day;
    }

    /// <summary>The whole log with its witness, and the whole chain, must give the expected status.</summary>
    private async Task ExpectPublicRecordAsync(ReportStatus expected, CancellationToken cancel)
    {
        var now = DemoWorld.CheckTime(days);
        var source = DemoWorld.Source(world.PublicOut);
        var log = await new LogVerifier(source).VerifyAsync(DemoWorld.ProgramId, 0, null, null, new VerifySettings(now), cancel).ConfigureAwait(false);
        Save("reports/log.json", log.ToCanonicalJson());
        Expect($"The file log with its witness is {Name(expected)}", log.Status == expected);
        if (chain is not null)
        {
            await chain.FinalizeAsync(cancel).ConfigureAwait(false);
            var onchain = await new OnchainVerifier(source, chain.Reader).VerifyAsync(DemoWorld.ProgramId, 0, now, cancel).ConfigureAwait(false);
            Save("reports/onchain.json", onchain.ToCanonicalJson());
            Expect($"The published files match the chain, which says {Name(expected)}", onchain.Status == expected);
        }
    }

    private async Task ExpectSamplesAsync(ReportStatus expected, CancellationToken cancel)
    {
        var all = true;
        foreach (var sample in world.Samples)
        {
            all &= (await VerifySampleAsync(sample, cancel).ConfigureAwait(false)).Status == expected;
        }
        Expect($"Sample customers are included, and see {Name(expected)}", all);
    }

    private Task<VerificationReport> VerifySampleAsync(string customerRef, CancellationToken cancel) => VerifyProofAsync(_days[^1].Built.Prove(customerRef), customerRef, cancel);

    private async Task<VerificationReport> VerifyProofAsync(InclusionProof proof, string customerRef, CancellationToken cancel)
    {
        var verifier = new ProofVerifier(_ => DemoWorld.Source(world.PublicOut), chain?.Reader);
        return (await verifier.VerifyAsync(proof.ToCanonicalJson(), customerRef, new VerifySettings(DemoWorld.CheckTime(days)), cancel).ConfigureAwait(false)).Report;
    }

    private void ExpectOnchainStatus(DemoDay day, StatementStatus status)
    {
        if (chain is not null)
        {
            var accepted = chain.Posts.Any(p => p.Seq == day.Built.Entry.Seq && p.Refusal is null);
            Expect($"The contract accepts day {day.Number} as {status.ToString().ToUpperInvariant()}", accepted && day.Built.Statement.Reconciliation.Status == status);
        }
    }

    /// <summary>The chance that at least one omitted customer checks, when each customer checks with a given chance.</summary>
    private static JsonArray DetectionTable()
    {
        var rows = new JsonArray();
        foreach (var omitted in new[] { 1, 10, 100, 1000 })
        {
            foreach (var rate in new[] { 0.01, 0.05, 0.2 })
            {
                rows.Add(new JsonObject { ["omitted_customers"] = omitted, ["checker_rate"] = rate, ["detection_probability"] = Math.Round(1 - Math.Pow(1 - rate, omitted), 6) });
            }
        }
        return rows;
    }

    private JsonObject DayJson(DemoDay day)
    {
        var section = day.Built.Statement.Reconciliation;
        return new JsonObject
        {
            ["day"] = day.Number,
            ["seq"] = day.Built.Entry.Seq,
            ["as_of"] = day.Built.Statement.AsOf.Text,
            ["liabilities"] = section.Liabilities.ToString(),
            ["attested_cash"] = section.AttestedCash.ToString(),
            ["adjusted_cash"] = section.AdjustedCash.ToString(),
            ["receivables"] = section.Receivables.ToString(),
            ["shortfall"] = Shortfall(day).ToString(),
            ["coverage_bps"] = section.CoverageBps,
            ["reconciling_bps"] = section.ReconcilingBps,
            ["root_hash"] = Hex.Encode(day.Built.Tree.Commitment.RootHash.Span),
            ["report_status"] = Name(day.Report.Status),
            ["accepted_onchain"] = chain is null ? null : chain.Posts.First(p => p.Seq == day.Built.Entry.Seq).Refusal is null,
        };
    }

    private static Amount Shortfall(DemoDay day) => Reconciler.Shortfall(day.Built.Statement.Reconciliation);

    private static string Name(ReportStatus status) => status.ToString().ToUpperInvariant();

    private void Expect(string text, bool met)
    {
        _expectations.Add(new DemoExpectation(text, met));
        print($"{(met ? "ok    " : "MISSED")}  {text}");
    }

    private void Save(string path, byte[] content) => SafeFiles.Create(Path.Combine(world.Root, path), content);

    private static void CopyFolder(string from, string to)
    {
        foreach (var path in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            SafeFiles.Create(Path.Combine(to, Path.GetRelativePath(from, path)), File.ReadAllBytes(path));
        }
    }
}
