using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using Pob.BankSim;
using Pob.Core;
using Pob.Core.Crypto;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Tree;

namespace Pob.Publisher.Tests;

/// <summary>A program, a simulated bank and folders on disk. Everything is fictional and generated.</summary>
internal sealed class PublisherFixture : IDisposable
{
    public const string ProgramId = "acme-pay-checking";

    public PublisherFixture(int minTreeSize = 4)
    {
        Root = Directory.CreateTempSubdirectory("pob-publish-").FullName;
        Bank = new SimulatedBank(
            "example-bank",
            "Example Bank, N.A.",
            BankSigner,
            [
                new SimulatedAccount(ProgramId, "FBO-001", "USD", new Amount(400000)),
                new SimulatedAccount(ProgramId, "FBO-002", "USD", new Amount(35000)),
                new SimulatedAccount("other-program", "FBO-009", "USD", new Amount(1)),
            ],
            Clock,
            new CountingEntropy());
        using var fintech = EcdsaSigner.Generate();
        fintech.WritePrivatePem(Path.Combine(Root, "fintech.private.pem"));
        FintechKeys = new Jwks([fintech.PublicKey]);
        EscrowKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        EscrowJwk = Jwk.FromParameters(EscrowKey.ExportParameters(false));
        File.WriteAllText(Path.Combine(Root, "escrow.public.jwk.json"), EscrowJwk.ToJsonNode().ToJsonString());
        SaveBankKeys();
        Config = new ProgramConfig
        {
            ProgramId = ProgramId,
            FintechId = "acme-pay",
            FintechName = "Acme Pay",
            Currency = "USD",
            CutoffTimeZone = "America/New_York",
            MinTreeSize = minTreeSize,
            Bank = new ProgramBank("example-bank", "bank.jwks.json", ["FBO-001", "FBO-002"]),
            SigningKeyPath = "fintech.private.pem",
            EscrowRecipientPath = "escrow.public.jwk.json",
            Policy = Policy.Default,
        };
        SaveConfig(Config);
    }

    public static Timestamp DayOne { get; } = Timestamp.Parse("2026-11-23T23:59:59-05:00");

    public static Timestamp DayTwo { get; } = Timestamp.Parse("2026-11-24T23:59:59-05:00");

    public static IReadOnlyList<LedgerEntry> Ledger { get; } =
    [
        new("cus_000001", 125000),
        new("cus_000002", -4100),
        new("cus_000003", 310000),
    ];

    public string Root { get; }

    public EcdsaSigner BankSigner { get; } = EcdsaSigner.Generate();

    public FakeTimeProvider Clock { get; } = new(DayOne.Value.AddHours(2));

    public SimulatedBank Bank { get; }

    public Jwks FintechKeys { get; }

    public ECDiffieHellman EscrowKey { get; }

    public Jwk EscrowJwk { get; }

    public ProgramConfig Config { get; }

    public string ConfigPath => Path.Combine(Root, "program.json");

    public string ProgramFolder => Path.Combine(Folders.PublicOut, "programs", ProgramId);

    public PublishFolders Folders => new(Path.Combine(Root, "public"), Path.Combine(Root, "proofs"), Path.Combine(Root, "escrow"));

    public void SaveConfig(ProgramConfig config) => File.WriteAllBytes(ConfigPath, config.ToCanonicalJson());

    public void SaveBankKeys() => File.WriteAllBytes(Path.Combine(Root, "bank.jwks.json"), Bank.Keys.ToCanonicalJson());

    public BuiltDay Publish(Timestamp asOf, IReadOnlyList<LedgerEntry>? ledger = null, IReadOnlyList<string>? attestations = null, ReconcilingItemsFile? items = null)
    {
        using var program = LoadedProgram.Load(ConfigPath, new PemFileKeyStore());
        return new DayPublisher(Clock, new CountingEntropy()).Publish(new PublishRequest
        {
            Program = program,
            AsOf = asOf,
            Ledger = ledger ?? Ledger,
            Attestations = attestations ?? Bank.Attest(ProgramId, asOf),
            Reconciling = items,
            Folders = Folders,
        });
    }

    public string[] AllFiles() => Directory.Exists(Folders.PublicOut) || Directory.Exists(Folders.EscrowOut) || Directory.Exists(Folders.ProofsOut)
        ? [.. new[] { Folders.PublicOut, Folders.ProofsOut, Folders.EscrowOut }.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*", SearchOption.AllDirectories))]
        : [];

    public string Read(params string[] parts) => File.ReadAllText(Path.Combine([ProgramFolder, .. parts]), Encoding.UTF8);

    public void WriteBankState(string path, string keyName)
    {
        using var signer = EcdsaSigner.Generate();
        signer.WritePrivatePem(Path.Combine(Root, keyName));
        var json = new JsonObject
        {
            ["bank_id"] = "example-bank",
            ["bank_name"] = "Example Bank, N.A.",
            ["signing_key"] = keyName,
            ["accounts"] = new JsonArray(new JsonObject
            {
                ["program_id"] = ProgramId,
                ["fbo_account_id"] = "FBO-001",
                ["currency"] = "USD",
                ["balance"] = "400000",
            }),
        };
        File.WriteAllText(path, json.ToJsonString());
    }

    public void Dispose()
    {
        Bank.Dispose();
        EscrowKey.Dispose();
        Directory.Delete(Root, recursive: true);
    }
}

/// <summary>Repeatable bytes for tests: every call starts one higher.</summary>
internal sealed class CountingEntropy : IEntropySource
{
    private byte _next;

    public void Fill(Span<byte> destination)
    {
        _next++;
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] = (byte)(_next + i);
        }
    }
}
