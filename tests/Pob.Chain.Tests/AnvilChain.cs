using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pob.Chain.Tests;

/// <summary>A local Anvil chain in its own process, with a fresh random account. No key is stored in the repository.</summary>
internal sealed class AnvilChain : IAsyncDisposable
{
    private readonly Process _process;
    private readonly HttpClient _client = new();

    private AnvilChain(Process process, Uri rpc)
    {
        _process = process;
        Rpc = rpc;
    }

    public Uri Rpc { get; }

    public string KeyText { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public string Address => new Nethereum.Web3.Accounts.Account(KeyText).Address;

    public ChainKey Key => ChainKey.Parse(KeyText);

    public static async Task<AnvilChain> StartAsync(ulong chainId = ChainConnection.Anvil, string? hardfork = "osaka", bool mine = true)
    {
        var port = FreePort();
        var start = new ProcessStartInfo(FindAnvil(), string.Create(CultureInfo.InvariantCulture, $"--port {port} --chain-id {chainId} --silent --timestamp 1795700000{(hardfork is null ? "" : $" --hardfork {hardfork}")}{(mine ? "" : " --no-mining")}"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var chain = new AnvilChain(Process.Start(start)!, new Uri(string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}/")));
        for (var i = 0; ; i++)
        {
            try
            {
                await chain.RequestAsync("eth_chainId", "[]");
                break;
            }
            catch (HttpRequestException) when (i < 200 && !chain._process.HasExited)
            {
                await Task.Delay(50);
            }
        }
        await chain.RequestAsync("anvil_setBalance", $"[\"{chain.Address}\",\"0xde0b6b3a7640000\"]");
        return chain;
    }

    public Task MineAsync(int blocks) => RequestAsync("anvil_mine", string.Create(CultureInfo.InvariantCulture, $"[\"0x{blocks:x}\"]"));

    /// <summary>Remembers the state, for <see cref="RevertAsync"/>.</summary>
    public async Task<string> SnapshotAsync() => (await RequestAsync("evm_snapshot", "[]")).GetString()!;

    /// <summary>Goes back to a remembered state. A snapshot works once.</summary>
    public Task RevertAsync(string snapshot) => RequestAsync("evm_revert", $"[\"{snapshot}\"]");

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            _process.Kill();
        }
        await _process.WaitForExitAsync();
        _process.Dispose();
        _client.Dispose();
    }

    private async Task<JsonElement> RequestAsync(string method, string parameters)
    {
        using var content = new StringContent($"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"{method}\",\"params\":{parameters}}}", Encoding.UTF8, "application/json");
        using var response = await _client.PostAsync(Rpc, content);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.TryGetProperty("error", out _).ShouldBeFalse(method);
        return doc.RootElement.GetProperty("result").Clone();
    }

    private static string FindAnvil()
    {
        var name = OperatingSystem.IsWindows() ? "anvil.exe" : "anvil";
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".foundry", "bin"));
        return folders.Where(f => f.Length > 0).Select(f => Path.Combine(f, name)).FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("These tests need Foundry. Install it so that anvil is on PATH or in ~/.foundry/bin.");
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
