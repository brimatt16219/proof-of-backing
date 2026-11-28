using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Pob.Core;
using Pob.Core.Crypto;
using Pob.Core.Json;
using Pob.Core.Keys;

namespace Pob.BankSim;

/// <summary>The simulator's state file. It is not a protocol format.</summary>
public sealed class BankStateFile
{
    /// <summary>The bank id.</summary>
    [JsonPropertyName("bank_id")]
    public required string BankId { get; init; }

    /// <summary>The bank name.</summary>
    [JsonPropertyName("bank_name")]
    public required string BankName { get; init; }

    /// <summary>The path of the bank's private key, relative to the state file.</summary>
    [JsonPropertyName("signing_key")]
    public required string SigningKey { get; init; }

    /// <summary>The accounts.</summary>
    [JsonPropertyName("accounts")]
    public required IReadOnlyList<BankStateAccount> Accounts { get; init; }

    /// <summary>Loads a state file and opens the bank.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatJson"/> when the file is malformed.</exception>
    public static SimulatedBank Open(string path, IKeyStore keyStore, TimeProvider clock, IEntropySource entropy)
    {
        ArgumentNullException.ThrowIfNull(keyStore);
        var state = Read(path);
        var keyPath = Path.GetFullPath(state.SigningKey, Path.GetDirectoryName(Path.GetFullPath(path))!);
        var accounts = state.Accounts.Select(a => new SimulatedAccount(a.ProgramId, a.FboAccountId, a.Currency, Amount.Parse(a.Balance))).ToArray();
        return new SimulatedBank(state.BankId, state.BankName, keyStore.OpenSigner(keyPath), accounts, clock, entropy);
    }

    /// <summary>Saves the balances of a running bank into its state file.</summary>
    public static void SaveBalances(string path, SimulatedBank bank)
    {
        ArgumentNullException.ThrowIfNull(bank);
        var json = new JsonObject
        {
            ["bank_id"] = bank.BankId,
            ["bank_name"] = bank.BankName,
            ["signing_key"] = Read(path).SigningKey,
            ["accounts"] = new JsonArray([.. bank.Accounts.Select(a => new JsonObject
            {
                ["program_id"] = a.ProgramId,
                ["fbo_account_id"] = a.FboAccountId,
                ["currency"] = a.Currency,
                ["balance"] = a.Balance.ToString(),
            })]),
        };
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, CanonicalJson.Serialize(json));
        File.Move(temporary, path, overwrite: true);
    }

    private static BankStateFile Read(string path)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<BankStateFile>(File.ReadAllBytes(path), System.Text.Json.JsonSerializerOptions.Strict)
                ?? throw new PobException(ErrorCodes.FormatJson, $"{path} is empty.");
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new PobException(ErrorCodes.FormatJson, $"{path} is not a valid bank state file: {ex.Message}", ex);
        }
    }
}

/// <summary>One account in the state file.</summary>
public sealed class BankStateAccount
{
    /// <summary>The program id.</summary>
    [JsonPropertyName("program_id")]
    public required string ProgramId { get; init; }

    /// <summary>The FBO account label.</summary>
    [JsonPropertyName("fbo_account_id")]
    public required string FboAccountId { get; init; }

    /// <summary>The currency code.</summary>
    [JsonPropertyName("currency")]
    public required string Currency { get; init; }

    /// <summary>The balance as an amount string.</summary>
    [JsonPropertyName("balance")]
    public required string Balance { get; init; }
}
