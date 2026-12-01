using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Pob.BankSim;
using Pob.Cli.Vectors;
using Pob.Core;
using Pob.Core.Escrow;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;
using Pob.Core.Reports;
using Pob.Core.Tree;
using Pob.Publisher;
using Pob.Verifier;
using Pob.Witness;

namespace Pob.Cli.Demo;

/// <summary>What goes wrong on a day. Amounts are in minor units.</summary>
internal sealed record DayFaults
{
    /// <summary>Money credited to customers that never reaches the bank.</summary>
    public long UnbackedCredits { get; init; }

    /// <summary>Missing cash that is called a timing difference.</summary>
    public long FalseItem { get; init; }

    /// <summary>A customer that is left out, or null.</summary>
    public string? Omitted { get; init; }

    /// <summary>How many days off the bank's date is.</summary>
    public int WrongDateDays { get; init; }
}

/// <summary>One published day.</summary>
/// <param name="Number">The day, counted from 1.</param>
/// <param name="Built">The day's artifacts.</param>
/// <param name="Report">The report of a verifier that checks the statement eight hours after the cutoff.</param>
internal sealed record DemoDay(int Number, BuiltDay Built, VerificationReport Report);

/// <summary>
/// A fictional fintech, bank, witness and escrow agent, with ledgers and dates that follow from a seed.
/// </summary>
internal sealed class DemoWorld : IDisposable
{
    public const string ProgramId = "acme-pay-checking";
    public const string WitnessId = "w1";

    private const string BankId = "example-bank";
    private const int SampleCount = 3;

    private static readonly DateOnly FirstDay = new(2026, 1, 5);
    private static readonly string[] Accounts = ["FBO-001", "FBO-002"];
    private static readonly PipeEscrowFormat EscrowFormat = new();

    private readonly DemoRandom _random;
    private readonly DemoClock _clock = new();
    private readonly EcdsaSigner _fintech;
    private readonly EcdsaSigner _bankSigner;
    private readonly EcdsaSigner _witness;
    private readonly Jwk _escrowJwk;
    private readonly SimulatedBank _bank;
    private readonly long[] _balances;
    private long _missing;

    public DemoWorld(string root, int customers, ulong seed)
    {
        Root = root;
        _random = new DemoRandom(seed);
        _fintech = DemoKeys.Signer(seed, "fintech");
        _bankSigner = DemoKeys.Signer(seed, "bank");
        _witness = DemoKeys.Signer(seed, "witness");
        EscrowKey = DemoKeys.Escrow(seed);
        _escrowJwk = Jwk.FromParameters(EscrowKey.ExportParameters(includePrivateParameters: false));
        _balances = [.. Enumerable.Range(0, customers).Select(_ => _random.Next(500) == 0 ? -(long)_random.Next(5_000) : _random.Next(200_000))];
        _clock.Now = Cutoff(1).Value;
        _bank = new SimulatedBank(
            BankId, "Example Bank, N.A.", _bankSigner, Accounts.Select(a => new SimulatedAccount(ProgramId, a, "USD", Amount.Zero)), _clock, _random);
        Program = new ProgramPublic
        {
            ProgramId = ProgramId,
            FintechId = "acme-pay",
            FintechName = "Acme Pay",
            Currency = "USD",
            BankId = BankId,
            FboAccounts = Accounts,
            Witnesses = [new ProgramWitness(WitnessId, new Jwks([_witness.PublicKey]))],
            Policy = Policy.Default,
        };
        Files = new ProgramFiles(Program, new Jwks([_fintech.PublicKey]), new Jwks([_bankSigner.PublicKey]));
    }

    public string Root { get; }

    public string PublicOut => Path.Combine(Root, "public");

    public string PrivateOut => Path.Combine(Root, "private");

    public ProgramPublic Program { get; }

    public ProgramFiles Files { get; }

    public EcdsaSigner Fintech => _fintech;

    public SimulatedBank Bank => _bank;

    public EcdsaSigner BankSigner => _bankSigner;

    public ECDiffieHellman EscrowKey { get; }

    /// <summary>The position after the newest day.</summary>
    public LogPosition Position { get; private set; } = LogPosition.Start;

    /// <summary>The ledger of the newest day, as published.</summary>
    public IReadOnlyList<LedgerEntry> Ledger { get; private set; } = [];

    /// <summary>The customers whose proofs are kept.</summary>
    public IReadOnlyList<string> Samples => [.. Enumerable.Range(1, Math.Min(SampleCount, _balances.Length)).Select(Ref)];

    public static string Ref(int number) => string.Create(CultureInfo.InvariantCulture, $"cus_{number:D6}");

    /// <summary>The cutoff of the n-th business day.</summary>
    public static Timestamp Cutoff(int day)
    {
        var date = FirstDay.AddDays(((day - 1) / 5 * 7) + ((day - 1) % 5));
        return Timestamp.Parse($"{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}T23:59:59-05:00");
    }

    /// <summary>When a verifier looks at a day.</summary>
    public static DateTimeOffset CheckTime(int day) => Cutoff(day).Value.AddHours(8);

    /// <summary>The sum of all positive balances, with everybody in it.</summary>
    public long TotalOwed => _balances.Where(b => b > 0).Sum();

    public static IPublicSource Source(string publicOut) => new FolderPublicSource(Path.Combine(publicOut, PublicPaths.ProgramFolder(ProgramId)));

    /// <summary>Runs one day: customers pay in and out, the bank attests, the fintech publishes and the witness co-signs.</summary>
    public async Task<DemoDay> RunDayAsync(int number, DayFaults faults, CancellationToken cancellationToken)
    {
        var pending = Trade();
        Credit(faults.UnbackedCredits);
        _missing += faults.UnbackedCredits + faults.FalseItem;
        var built = Build(number, pending, faults);
        Write(PublicOut, built, proofs: true);
        Advance(built);
        await CosignAsync(PublicOut, cancellationToken).ConfigureAwait(false);
        var report = StatementVerifier.Verify(built.StatementJws, Files, new VerifySettings(CheckTime(number)));
        return new DemoDay(number, built, report);
    }

    /// <summary>Publishes a second statement for the next day into another folder, with one customer's balance changed.</summary>
    public BuiltDay BuildSecondView(BuiltDay first, string publicOut)
    {
        var other = Ledger.ToArray();
        var changed = Array.FindIndex(other, e => e.Balance > 1);
        other[changed] = other[changed] with { Balance = other[changed].Balance / 2 };
        var day = DayBuilder.Build(
            Inputs(first.Statement.AsOf, first.Statement.PublishedAt, other, first.Statement.Attestations, first.Statement.Reconciliation.Items, PositionOf(first), Secret(), BalancesOf(first)),
            _fintech,
            EscrowFormat);
        Write(publicOut, day, proofs: false);
        return day;
    }

    /// <summary>Runs the witness over a public folder. Returns null when it co-signed, otherwise why it refused.</summary>
    public async Task<string?> CosignAsync(string publicOut, CancellationToken cancellationToken)
    {
        using var store = WitnessStore.Open(Path.Combine(PrivateOut, "witness-state.json"), WitnessId);
        var witness = new CheckpointWitness(store, _witness, _clock, evidence => SafeFiles.Create(Path.Combine(Root, "evidence", "fork.json"), evidence.ToCanonicalJson()));
        var result = await witness.CosignAsync(Source(publicOut), ProgramId, cancellationToken).ConfigureAwait(false);
        if (result.Cosignature is not { } cosignature)
        {
            return result.Detail;
        }
        var path = Path.Combine(publicOut, PublicPaths.ProgramFolder(ProgramId), PublicPaths.Cosignature(result.Seq, WitnessId));
        SafeFiles.Create(path, Encoding.ASCII.GetBytes(cosignature));
        return null;
    }

    public void Dispose()
    {
        _fintech.Dispose();
        _bank.Dispose();
        _witness.Dispose();
        EscrowKey.Dispose();
    }

    /// <summary>Customers pay in and out. Returns what was credited but reaches the bank only tomorrow.</summary>
    private long Trade()
    {
        long pending = 0;
        for (var i = 0; i < Math.Max(1, _balances.Length / 50); i++)
        {
            var customer = _random.Next(_balances.Length);
            var amount = 1 + _random.Next(20_000);
            if (_random.Next(2) == 0)
            {
                _balances[customer] += amount;
                pending += _random.Next(10) == 0 ? amount : 0;
            }
            else if (_balances[customer] >= amount)
            {
                _balances[customer] -= amount;
            }
        }
        return pending;
    }

    private void Credit(long total)
    {
        const int receivers = 20;
        for (var i = 0; total > 0 && i < receivers; i++)
        {
            var part = i == receivers - 1 ? total : Math.Min(total, (total / (receivers - i)) + 1);
            _balances[_random.Next(_balances.Length)] += part;
            total -= part;
        }
    }

    private BuiltDay Build(int number, long pending, DayFaults faults)
    {
        var entries = _balances.Select((b, i) => new LedgerEntry(Ref(i + 1), b)).Where(e => e.CustomerRef != faults.Omitted).ToArray();
        Ledger = entries;
        var liabilities = entries.Where(e => e.Balance > 0).Sum(e => e.Balance);
        var fees = 100 + _random.Next(10_000);
        var cash = liabilities - pending + fees - _missing;
        var second = cash / 10;
        _bank.SetBalance(ProgramId, Accounts[0], new Amount((ulong)(cash - second)));
        _bank.SetBalance(ProgramId, Accounts[1], new Amount((ulong)second));

        var asOf = Cutoff(number);
        _clock.Now = asOf.Value.AddHours(2);
        _bank.WrongDateDays = faults.WrongDateDays;
        var attestations = _bank.Attest(ProgramId, asOf);
        var items = new List<ReconcilingItem>
        {
            new("pending_ach_credit", true, new Amount((ulong)pending), "Deposits that settle tomorrow"),
            new("fee_income_unswept", false, new Amount((ulong)fees), "Fees not moved out yet"),
        };
        if (faults.FalseItem > 0)
        {
            items.Add(new ReconcilingItem("other", true, new Amount((ulong)_missing), "Timing difference"));
        }
        return DayBuilder.Build(
            Inputs(asOf, Timestamp.From(asOf.Value.AddHours(2)), entries, attestations, items, Position, Secret(), [.. _bank.Accounts.Select(a => a.Balance)]),
            _fintech,
            EscrowFormat);
    }

    private DayInputs Inputs(
        Timestamp asOf,
        Timestamp publishedAt,
        IReadOnlyList<LedgerEntry> ledger,
        IReadOnlyList<string> attestations,
        IReadOnlyList<ReconcilingItem> items,
        LogPosition position,
        byte[] secret,
        IReadOnlyList<Amount> balances) => new()
        {
            Program = Program,
            MinTreeSize = MerkleSumTree.DefaultMinTreeSize,
            AsOf = asOf,
            PublishedAt = publishedAt,
            Ledger = ledger,
            Attestations = attestations,
            AttestedBalances = balances,
            Items = items,
            Position = position,
            DailySecret = secret,
            EscrowRecipient = _escrowJwk,
        };

    private byte[] Secret()
    {
        var secret = new byte[TreeHash.Size];
        _random.Fill(secret);
        return secret;
    }

    private void Advance(BuiltDay day) =>
        Position = new LogPosition(day.Entry.Seq + 1, day.Entry.EntryHash(), Hex.Encode(day.Statement.Compact.Digest.Span), day.Statement.AsOf);

    private static LogPosition PositionOf(BuiltDay day) =>
        new(day.Entry.Seq, day.Statement.Log.PrevEntryHash, day.Statement.Log.PrevStatementDigest, null);

    private static IReadOnlyList<Amount> BalancesOf(BuiltDay day) =>
        [.. day.Statement.Attestations.Select(a => BankAttestation.Parse(JwsCompact.Parse(a).PayloadBytes).LedgerBalance)];

    /// <summary>Writes the public files and the escrow bundle. Only the sample customers' proofs are kept, so a demo does not write millions of files.</summary>
    private void Write(string publicOut, BuiltDay day, bool proofs)
    {
        var layout = new PublicLayout(publicOut, ProgramId);
        layout.WriteProgram(Program, _fintech.PublicKey, new Jwks([_bankSigner.PublicKey]));
        foreach (var (path, content) in layout.DayFiles(day))
        {
            SafeFiles.Create(path, content);
        }
        SafeFiles.Replace(layout.LatestCheckpoint, Encoding.ASCII.GetBytes(day.CheckpointJws));
        if (!proofs)
        {
            return;
        }
        var seq = day.Entry.Seq.ToString(CultureInfo.InvariantCulture);
        SafeFiles.Create(EscrowPath(day.Entry.Seq), day.Escrow.ToCanonicalJson(), ownerOnly: true);
        foreach (var sample in Samples.Where(s => Ledger.Any(e => e.CustomerRef == s)))
        {
            var account = Hex.Encode(TreeHash.Account(ProgramId, sample));
            SafeFiles.Create(Path.Combine(PrivateOut, "proofs", ProgramId, seq, $"{account}.json"), day.Prove(sample).ToCanonicalJson(), ownerOnly: true);
        }
    }

    /// <summary>Writes the escrow agent's demo key and a configuration for the demo app, so that other commands can use the files.</summary>
    /// <param name="rpc">The chain endpoint, or null.</param>
    /// <param name="registry">The registry, or null.</param>
    public void WriteHelpers(string? rpc, string? registry)
    {
        SafeFiles.Create(Path.Combine(PrivateOut, "escrow.private.pem"), Encoding.ASCII.GetBytes(EscrowKey.ExportPkcs8PrivateKeyPem() + "\n"), ownerOnly: true);
        var config = new JsonObject { ["program_id"] = ProgramId, ["public_dir"] = "../public", ["proofs_dir"] = "proofs", ["customers_file"] = "customers.json" };
        if (rpc is not null && registry is not null)
        {
            config["rpc_url"] = rpc;
            config["registry"] = registry;
        }
        SafeFiles.Create(Path.Combine(PrivateOut, "demo-app.json"), VectorCase.Pretty(config));
    }

    public string EscrowPath(long seq) => Path.Combine(PrivateOut, "escrow", ProgramId, string.Create(CultureInfo.InvariantCulture, $"{seq}.escrow.json"));
}
