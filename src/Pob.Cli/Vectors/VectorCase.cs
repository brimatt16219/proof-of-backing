using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pob.Core;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Json;
using Pob.Core.Reports;
using Pob.Verifier;

namespace Pob.Cli.Vectors;

/// <summary>What a case is verified with.</summary>
internal enum VectorKind
{
    /// <summary>A statement alone.</summary>
    Statement,

    /// <summary>A customer proof with its statement and checkpoint.</summary>
    Inclusion,

    /// <summary>A whole file log.</summary>
    Log,

    /// <summary>A whole public folder and the state of a registry.</summary>
    Onchain,
}

/// <summary>What the registry contract must decide about a case's statement.</summary>
internal enum ChainDecision
{
    /// <summary>It is accepted.</summary>
    Accept,

    /// <summary>It is refused.</summary>
    Reject,

    /// <summary>It cannot be posted, or only its JSON form is wrong, which the contract cannot see.</summary>
    NotApplicable,
}

/// <summary>One shared test vector: its inputs as files, and how to verify them.</summary>
internal sealed record VectorCase
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\n" };

    public required string Name { get; init; }

    public required string Description { get; init; }

    public required VectorKind Kind { get; init; }

    public required ChainDecision Chain { get; init; }

    public required Timestamp Now { get; init; }

    public string CustomerRef { get; init; } = string.Empty;

    public int Quorum { get; init; }

    public int MinTreeSize { get; init; }

    public string DailySecret { get; init; } = string.Empty;

    /// <summary>Every other file, by its path in the case folder.</summary>
    public required IReadOnlyDictionary<string, byte[]> Files { get; init; }

    /// <summary>True when the day was built honestly, so every value can be recomputed from the ledger.</summary>
    public bool HasLedger => Files.ContainsKey(VectorFiles.Ledger);

    public string Text(string path) => Encoding.UTF8.GetString(Files[path]);

    public ProgramFiles Program() => new(
        ProgramPublic.Parse(Files[VectorFiles.Program]),
        ProgramFiles.ParseKeys(Files[VectorFiles.FintechKeys]),
        ProgramFiles.ParseKeys(Files[VectorFiles.BankKeys]));

    /// <summary>Verifies the case. The verifier's name is replaced, so that every implementation gives the same bytes.</summary>
    public async Task<VerificationReport> VerifyAsync(CancellationToken cancellationToken)
    {
        var settings = new VerifySettings(Now.Value);
        var report = Kind switch
        {
            VectorKind.Statement => StatementVerifier.Verify(Text(VectorFiles.Statement), Program(), settings),
            VectorKind.Inclusion => OfflineProofVerifier.Verify(OfflineProof(), settings),
            VectorKind.Onchain => await new OnchainVerifier(new MemorySource(Files, VectorFiles.PublicFolder), VectorRegistry.Parse(Files[VectorFiles.Registry]))
                .VerifyAsync(VectorFactory.ProgramId, 0, Now.Value, cancellationToken).ConfigureAwait(false),
            _ => await new LogVerifier(new MemorySource(Files, VectorFiles.PublicFolder))
                .VerifyAsync(VectorFactory.ProgramId, 0, Quorum, null, settings, cancellationToken).ConfigureAwait(false),
        };
        return report with { Verifier = VectorFiles.VerifierName };
    }

    private OfflineProof OfflineProof()
    {
        var program = Program();
        return new OfflineProof
        {
            ProofFile = Files[VectorFiles.Proof],
            CustomerRef = CustomerRef,
            StatementJws = Text(VectorFiles.Statement),
            CheckpointJws = Text(VectorFiles.Checkpoint),
            Cosignatures = [.. Files.Keys.Where(k => k.StartsWith(VectorFiles.Cosignatures, StringComparison.Ordinal)).Order(StringComparer.Ordinal).Select(Text)],
            Witnesses = program.Program.Witnesses,
            Quorum = Quorum,
            Files = program,
        };
    }

    public void Save(string folder)
    {
        foreach (var (path, content) in Files.Append(new(VectorFiles.Case, Pretty(ToJson()))))
        {
            var target = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, content);
        }
    }

    /// <summary>Reads a case folder.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatSchema"/> when the case file is malformed.</exception>
    public static VectorCase Load(string folder)
    {
        var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(p => Path.GetRelativePath(folder, p).Replace('\\', '/'), File.ReadAllBytes, StringComparer.Ordinal);
        if (!files.Remove(VectorFiles.Case, out var json))
        {
            throw new PobException(ErrorCodes.FormatSchema, $"{folder} has no {VectorFiles.Case}.");
        }
        using var doc = StrictJson.Parse(json);
        var root = doc.RootElement;
        try
        {
            return new VectorCase
            {
                Name = root.GetProperty("name").GetString()!,
                Description = root.GetProperty("description").GetString()!,
                Kind = Enum.Parse<VectorKind>(root.GetProperty("kind").GetString()!, ignoreCase: true),
                Chain = Enum.Parse<ChainDecision>(root.GetProperty("chain").GetString()!.Replace("_", string.Empty, StringComparison.Ordinal), ignoreCase: true),
                Now = Timestamp.Parse(root.GetProperty("now").GetString()!),
                CustomerRef = root.GetProperty("customer_ref").GetString()!,
                Quorum = root.GetProperty("quorum").GetInt32(),
                MinTreeSize = root.GetProperty("min_tree_size").GetInt32(),
                DailySecret = root.GetProperty("daily_secret").GetString()!,
                Files = files,
            };
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new PobException(ErrorCodes.FormatSchema, $"{folder} has a malformed {VectorFiles.Case}: {ex.Message}", ex);
        }
    }

    /// <summary>Readable JSON with a final newline.</summary>
    public static byte[] Pretty(JsonNode json) => Encoding.UTF8.GetBytes(json.ToJsonString(Indented) + "\n");

    private JsonObject ToJson() => new()
    {
        ["typ"] = "pob.test-vector",
        ["name"] = Name,
        ["description"] = Description,
        ["kind"] = Kind.ToString().ToLowerInvariant(),
        ["chain"] = Chain switch
        {
            ChainDecision.Accept => "accept",
            ChainDecision.Reject => "reject",
            _ => "not_applicable",
        },
        ["now"] = Now.Text,
        ["customer_ref"] = CustomerRef,
        ["quorum"] = Quorum,
        ["min_tree_size"] = MinTreeSize,
        ["daily_secret"] = DailySecret,
    };

    private sealed class MemorySource(IReadOnlyDictionary<string, byte[]> files, string folder) : IPublicSource
    {
        public Task<byte[]?> TryReadAsync(string relativePath, CancellationToken cancellationToken) =>
            Task.FromResult(files.GetValueOrDefault(folder + relativePath));
    }
}

/// <summary>File names in a case folder.</summary>
internal static class VectorFiles
{
    public const string VerifierName = "pob-test-vectors";
    public const string Case = "case.json";
    public const string Ledger = "ledger.csv";
    public const string Program = "program.public.json";
    public const string FintechKeys = "fintech.jwks.json";
    public const string BankKeys = "bank.jwks.json";
    public const string Statement = "statement.jws";
    public const string Proof = "proof.json";
    public const string Checkpoint = "checkpoint.jws";
    public const string Cosignatures = "cosignatures/";
    public const string Escrow = "escrow.json";
    public const string Registry = "registry.json";
    public const string PublicFolder = "public/";
    public const string Expected = "expected.json";
    public const string ExpectedReport = "expected-report.json";
}
