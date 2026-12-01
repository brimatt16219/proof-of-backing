using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pob.Chain;
using Pob.Core;
using Pob.Core.Compact;
using Pob.Core.Formats;
using Pob.Core.Keys;

namespace Pob.Cli.Demo;

/// <summary>What the registry decided about one post.</summary>
/// <param name="Seq">The sequence number.</param>
/// <param name="Transaction">The transaction hash, or null when refused.</param>
/// <param name="Refusal">Why it was refused, or null.</param>
internal sealed record DemoPost(long Seq, string? Transaction, string? Refusal);

/// <summary>A fresh registry for one scenario, on a local Anvil chain or Base Sepolia.</summary>
internal sealed class DemoChain
{
    private readonly ulong _chainId;
    private readonly RegistryClient _client;
    private readonly string _registryId;
    private readonly Jwks _bankKeys;

    private DemoChain(Uri rpc, ulong chainId, RegistryClient client, string registryId, Jwks bankKeys)
    {
        Rpc = rpc;
        _chainId = chainId;
        _client = client;
        _registryId = registryId;
        _bankKeys = bankKeys;
    }

    /// <summary>The chain endpoint.</summary>
    public Uri Rpc { get; }

    /// <summary>Every post so far.</summary>
    public List<DemoPost> Posts { get; } = [];

    public RegistryClient Reader => _client;

    /// <summary>Deploys the contracts, and registers the bank and the program.</summary>
    /// <param name="rpc">The chain endpoint.</param>
    /// <param name="loadKey">Reads the account key. A local Anvil chain gets a random funded account instead.</param>
    /// <param name="world">The fictional parties.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    public static async Task<DemoChain> StartAsync(Uri rpc, Func<ChainKey> loadKey, DemoWorld world, CancellationToken cancellationToken)
    {
        var chainId = (await ChainConnection.ReadOnlyAsync(rpc, cancellationToken).ConfigureAwait(false)).ChainId;
        ChainKey key;
        if (chainId == ChainConnection.Anvil)
        {
            key = ChainKey.Parse(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)));
        }
        else
        {
            key = loadKey();
        }
        var connection = await ChainConnection.SendingAsync(rpc, key, cancellationToken).ConfigureAwait(false);
        if (chainId == ChainConnection.Anvil)
        {
            await RequestAsync(rpc, "anvil_setBalance", [connection.Sender.Text, "0xde0b6b3a7640000"], cancellationToken).ConfigureAwait(false);
        }

        var client = await RegistryClient.DeployAsync(connection, cancellationToken).ConfigureAwait(false);
        var bankKey = world.BankSigner.PublicKey;
        var bank = client.BankMessage(bankKey, new Uri("https://bank.example/.well-known/pob/jwks.json"));
        await client.RegisterBankAsync(bankKey, bank, world.Bank.ApproveDirectory(bank), cancellationToken).ConfigureAwait(false);
        var message = client.ProgramMessage(world.Program, connection.Sender, world.Fintech.PublicKey, ChainMessages.BankId(bankKey));
        var (id, _) = await client.RegisterProgramAsync(
            message, CompactSignature.Sign(message.Preimage(), world.Fintech), world.Bank.ApproveProgram(message), cancellationToken).ConfigureAwait(false);
        return new DemoChain(rpc, chainId, client, id, world.Files.BankKeys);
    }

    /// <summary>Posts a statement, and records a refusal instead of failing.</summary>
    public async Task<DemoPost> PostAsync(Statement statement, CancellationToken cancellationToken)
    {
        DemoPost post;
        try
        {
            post = new DemoPost(statement.Log.Seq, await _client.PostAsync(_registryId, statement, _bankKeys, cancellationToken).ConfigureAwait(false), null);
        }
        catch (PobException ex) when (ex.Code == ErrorCodes.ChainRefused)
        {
            post = new DemoPost(statement.Log.Seq, null, ex.Message);
        }
        Posts.Add(post);
        return post;
    }

    /// <summary>Makes every post final on a local Anvil chain. On other chains this takes its time.</summary>
    public Task FinalizeAsync(CancellationToken cancellationToken) =>
        _chainId == ChainConnection.Anvil ? RequestAsync(Rpc, "anvil_mine", ["0x64"], cancellationToken) : Task.CompletedTask;

    /// <summary>The addresses and transactions. They differ from run to run.</summary>
    public JsonObject ToJson() => new()
    {
        ["chain_id"] = _chainId,
        ["directory"] = _client.Directory.Text,
        ["registry"] = _client.Registry.Text,
        ["registry_id"] = _registryId,
        ["posts"] = new JsonArray([.. Posts.Select(p => new JsonObject { ["seq"] = p.Seq, ["transaction"] = p.Transaction, ["refusal"] = p.Refusal })]),
    };

    private static async Task RequestAsync(Uri rpc, string method, JsonArray parameters, CancellationToken cancellationToken)
    {
        using var http = new HttpClient();
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters };
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(rpc, content, cancellationToken).ConfigureAwait(false);
        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        if (answer.RootElement.TryGetProperty("error", out var error))
        {
            throw new PobException(ErrorCodes.ChainRpc, string.Create(CultureInfo.InvariantCulture, $"{method} failed: {error.GetRawText()}"));
        }
    }
}
