using System.Text.Json;
using Nethereum.Util;

namespace Pob.Chain;

/// <summary>The embedded bytecode and error names of a contract, exported from the Foundry build.</summary>
internal sealed class ContractArtifact
{
    private readonly Dictionary<string, string> _errors;

    private ContractArtifact(string bytecode, Dictionary<string, string> errors)
    {
        Bytecode = bytecode;
        _errors = errors;
    }

    public static ContractArtifact Directory { get; } = Load("BankDirectory");

    public static ContractArtifact Registry { get; } = Load("PobRegistry");

    /// <summary>The creation bytecode, 0x hex.</summary>
    public string Bytecode { get; }

    /// <summary>The name of a custom error, or null when the data is not one of this contract's errors.</summary>
    public string? ErrorName(string? revertData) =>
        revertData is { Length: >= 10 } ? _errors.GetValueOrDefault(revertData[..10].ToLowerInvariant()) : null;

    private static ContractArtifact Load(string name)
    {
        using var stream = typeof(ContractArtifact).Assembly.GetManifestResourceStream($"Pob.Chain.{name}.json")
            ?? throw new InvalidOperationException($"The embedded contract {name} is missing.");
        using var doc = JsonDocument.Parse(stream);
        var errors = doc.RootElement.GetProperty("abi").EnumerateArray()
            .Where(e => e.GetProperty("type").GetString() == "error" && e.GetProperty("inputs").GetArrayLength() == 0)
            .Select(e => e.GetProperty("name").GetString()!)
            .ToDictionary(n => $"0x{Sha3Keccack.Current.CalculateHash($"{n}()")[..8]}", n => n, StringComparer.Ordinal);
        return new ContractArtifact(doc.RootElement.GetProperty("bytecode").GetString()!, errors);
    }
}
