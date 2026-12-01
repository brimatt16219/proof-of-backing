using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pob.EndToEnd.Tests;

/// <summary>
/// An installed Chrome or Edge, without a window, in a temporary profile. It is driven through the DevTools protocol.
/// Without a browser these tests fail; they are not skipped.
/// </summary>
internal sealed class Browser : IAsyncDisposable
{
    private readonly Process _process;
    private readonly string _profile;
    private readonly ClientWebSocket _socket = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private Task _reading = Task.CompletedTask;
    private int _lastId;

    private Browser(Process process, string profile)
    {
        _process = process;
        _profile = profile;
    }

    public static async Task<Browser> StartAsync()
    {
        var profile = Directory.CreateTempSubdirectory("pob-browser-").FullName;
        var start = new ProcessStartInfo(Find()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var argument in new[]
        {
            "--headless=new", "--remote-debugging-port=0", $"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check", "--disable-gpu",
            "--disable-background-networking", "--disable-component-update", "--disable-sync", "--disable-extensions", "about:blank",
        })
        {
            start.ArgumentList.Add(argument);
        }
        var process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var browser = new Browser(process, profile);
        try
        {
            await browser._socket.ConnectAsync(await browser.AddressAsync(), CancellationToken.None);
        }
        catch
        {
            await browser.DisposeAsync();
            throw;
        }
        browser._reading = browser.ReadAsync();
        return browser;
    }

    /// <summary>Opens a page with its own cookies, and a virtual authenticator that holds passkeys.</summary>
    public async Task<BrowserPage> NewPageAsync(DateTimeOffset now)
    {
        var context = (await SendAsync("Target.createBrowserContext", [])).GetProperty("browserContextId").GetString();
        var target = (await SendAsync("Target.createTarget", new() { ["url"] = "about:blank", ["browserContextId"] = context })).GetProperty("targetId").GetString();
        var session = (await SendAsync("Target.attachToTarget", new() { ["targetId"] = target, ["flatten"] = true })).GetProperty("sessionId").GetString()!;
        var page = new BrowserPage(this, session);
        await page.SetUpAsync(now);
        return page;
    }

    public async Task<JsonElement> SendAsync(string method, JsonObject parameters, string? session = null)
    {
        var id = Interlocked.Increment(ref _lastId);
        var answer = _pending[id] = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var message = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters };
        if (session is not null)
        {
            message["sessionId"] = session;
        }
        await _sending.WaitAsync();
        try
        {
            await _socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, _stop.Token);
        }
        finally
        {
            _sending.Release();
        }
        return await answer.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync();
        await _stop.CancelAsync();
        await _reading;
        _socket.Dispose();
        _process.Dispose();
        _sending.Dispose();
        _stop.Dispose();
        // Child processes can hold files for a moment after they were stopped.
        for (var i = 0; Directory.Exists(_profile); i++)
        {
            try
            {
                Directory.Delete(_profile, recursive: true);
            }
            catch (Exception ex) when (i < 300 && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100);
            }
        }
    }

    /// <summary>Asks the browser to close, so that its child processes end too, and stops it if it does not.</summary>
    private async Task CloseAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                await _socket.SendAsync("""{"id":0,"method":"Browser.close"}"""u8.ToArray(), WebSocketMessageType.Text, true, limit.Token);
                await _process.WaitForExitAsync(limit.Token);
                return;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
            // It is stopped below.
        }
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
        }
        await _process.WaitForExitAsync();
    }

    private async Task<Uri> AddressAsync()
    {
        var file = Path.Combine(_profile, "DevToolsActivePort");
        for (var i = 0; ; i++)
        {
            if (_process.HasExited || i > 600)
            {
                throw new InvalidOperationException("The browser did not start.");
            }
            try
            {
                if (File.Exists(file) && await File.ReadAllLinesAsync(file) is [var port, var path, ..])
                {
                    return new Uri($"ws://127.0.0.1:{port}{path}");
                }
            }
            catch (IOException)
            {
                // The browser is still writing the file.
            }
            await Task.Delay(50);
        }
    }

    private async Task ReadAsync()
    {
        var buffer = new byte[1 << 16];
        using var message = new MemoryStream();
        try
        {
            while (true)
            {
                var result = await _socket.ReceiveAsync(buffer, _stop.Token);
                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                {
                    continue;
                }
                using var doc = JsonDocument.Parse(message.ToArray());
                message.SetLength(0);
                if (doc.RootElement.TryGetProperty("id", out var id) && _pending.TryRemove(id.GetInt32(), out var answer))
                {
                    if (doc.RootElement.TryGetProperty("error", out var error))
                    {
                        answer.SetException(new InvalidOperationException(error.GetRawText()));
                    }
                    else
                    {
                        answer.SetResult(doc.RootElement.GetProperty("result").Clone());
                    }
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
            foreach (var answer in _pending.Values)
            {
                answer.TrySetException(new InvalidOperationException("The browser connection ended.", ex));
            }
        }
    }

    private static string Find()
    {
        var programs = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }.Select(Environment.GetFolderPath);
        string[] candidates = OperatingSystem.IsWindows()
            ? [.. programs.SelectMany(p => new[] { Path.Combine(p, @"Google\Chrome\Application\chrome.exe"), Path.Combine(p, @"Microsoft\Edge\Application\msedge.exe") })]
            : ["/usr/bin/google-chrome", "/usr/bin/google-chrome-stable", "/usr/bin/chromium", "/usr/bin/chromium-browser", "/usr/bin/microsoft-edge"];
        return candidates.FirstOrDefault(File.Exists) ?? throw new InvalidOperationException("These tests need an installed Chrome, Chromium or Edge.");
    }
}

/// <summary>One page with its own cookies and authenticator.</summary>
internal sealed class BrowserPage(Browser browser, string session)
{
    private string _authenticator = string.Empty;

    private Task<JsonElement> SendAsync(string method, JsonObject parameters) => browser.SendAsync(method, parameters, session);

    public async Task SetUpAsync(DateTimeOffset now)
    {
        await SendAsync("Page.enable", []);
        await SendAsync("WebAuthn.enable", []);
        _authenticator = (await SendAsync("WebAuthn.addVirtualAuthenticator", new()
        {
            ["options"] = new JsonObject
            {
                ["protocol"] = "ctap2",
                ["transport"] = "internal",
                ["hasResidentKey"] = true,
                ["hasUserVerification"] = true,
                ["isUserVerified"] = true,
                ["automaticPresenceSimulation"] = true,
            },
        })).GetProperty("authenticatorId").GetString()!;
        // The page reads the browser's clock, so the test sets it.
        await SendAsync("Page.addScriptToEvaluateOnNewDocument", new()
        {
            ["source"] = $"{{ const Real = Date; globalThis.Date = class extends Real {{ constructor(...a) {{ super(...(a.length ? a : [{now.ToUnixTimeMilliseconds()}])); }} }}; }}",
        });
    }

    public async Task OpenAsync(string address)
    {
        await SendAsync("Page.navigate", new() { ["url"] = address });
        await WaitAsync("document.readyState === 'complete' && ![...document.querySelectorAll('button')].some(b => b.disabled) && document.getElementById('error') !== null");
    }

    /// <summary>Evaluates an expression and waits for its promise.</summary>
    public async Task<JsonElement> EvaluateAsync(string expression)
    {
        var result = await SendAsync("Runtime.evaluate", new() { ["expression"] = expression, ["awaitPromise"] = true, ["returnByValue"] = true });
        return result.TryGetProperty("exceptionDetails", out var details)
            ? throw new InvalidOperationException(details.GetRawText())
            : result.GetProperty("result").TryGetProperty("value", out var value) ? value : default;
    }

    public async Task<string> TextAsync(string expression) => (await EvaluateAsync(expression)).GetString() ?? string.Empty;

    /// <summary>Clicks a button and waits until the page is done.</summary>
    public async Task ClickAsync(string selector)
    {
        await EvaluateAsync($"document.querySelector('{selector}').click()");
        await WaitAsync("![...document.querySelectorAll('button')].some(b => b.disabled)");
    }

    public async Task WaitAsync(string condition)
    {
        for (var i = 0; !(await EvaluateAsync(condition)).GetBoolean(); i++)
        {
            (i < 600).ShouldBeTrue(condition);
            await Task.Delay(50);
        }
    }

    /// <summary>Gives the authenticator a passkey that no server knows.</summary>
    public async Task AddPasskeyAsync()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await SendAsync("WebAuthn.addCredential", new()
        {
            ["authenticatorId"] = _authenticator,
            ["credential"] = new JsonObject
            {
                ["credentialId"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)),
                ["isResidentCredential"] = true,
                ["rpId"] = "localhost",
                ["privateKey"] = Convert.ToBase64String(key.ExportPkcs8PrivateKey()),
                ["userHandle"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                ["signCount"] = 0,
            },
        });
    }

    public Task SetUserVerifiedAsync(bool verified) =>
        SendAsync("WebAuthn.setUserVerified", new() { ["authenticatorId"] = _authenticator, ["isUserVerified"] = verified });

    public async Task<int> PasskeyCountAsync() =>
        (await SendAsync("WebAuthn.getCredentials", new() { ["authenticatorId"] = _authenticator })).GetProperty("credentials").GetArrayLength();
}
