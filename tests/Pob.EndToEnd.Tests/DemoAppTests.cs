using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Pob.Chain;
using Pob.Chain.Tests;
using Pob.Core;
using Pob.Core.Compact;
using Pob.Core.Crypto;
using Pob.Core.Keys;
using Pob.Core.Tree;
using Pob.DemoApp;
using Pob.Publisher;
using Pob.Publisher.Tests;

namespace Pob.EndToEnd.Tests;

/// <summary>The demo app in a real browser with a virtual authenticator, and its routes over HTTP.</summary>
public sealed class DemoAppTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = PublisherFixture.DayOne.Value.AddHours(5);

    private readonly PublisherFixture _f = new();
    private readonly int _port = FreePort();
    private readonly List<IAsyncDisposable> _running = [];
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false });
    private CustomerStore _enrollment = null!;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var item in Enumerable.Reverse(_running))
        {
            await item.DisposeAsync();
        }
        _http.Dispose();
        _f.Dispose();
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string Origin => DemoServer.Origin(_port);

    private DemoConfig Config => new()
    {
        ProgramId = PublisherFixture.ProgramId,
        PublicDir = _f.Folders.PublicOut,
        ProofsDir = _f.Folders.ProofsOut,
        CustomersFile = Path.Combine(_f.Root, "customers.json"),
    };

    /// <summary>Starts the app after its customers were enrolled, as the app reads its file only once.</summary>
    private async Task<string[]> StartAsync(DemoConfig config, params string[] customers)
    {
        _enrollment = CustomerStore.Open(config.CustomersFile, new SystemEntropySource());
        string[] codes = [.. customers.Select(_enrollment.Enroll)];
        var app = DemoServer.Build(config, _port, _f.Clock, new SystemEntropySource());
        _running.Add(app);
        await app.StartAsync(Cancel);
        return codes;
    }

    private async Task<BrowserPage> OpenPageAsync()
    {
        var browser = await Browser.StartAsync();
        _running.Add(browser);
        return await NewPageAsync(browser);
    }

    private async Task<BrowserPage> NewPageAsync(Browser browser)
    {
        var page = await browser.NewPageAsync(Now);
        await page.OpenAsync(Origin);
        return page;
    }

    private static async Task RegisterAsync(BrowserPage page, string code)
    {
        await page.EvaluateAsync($"document.getElementById('code').value = '{code}'");
        await page.ClickAsync("#register button");
    }

    private static Task<string> MessageAsync(BrowserPage page) => page.TextAsync("document.getElementById('message').textContent");

    private static Task<string> ErrorAsync(BrowserPage page) => page.TextAsync("document.getElementById('error').textContent");

    private static Task<string> FactsAsync(BrowserPage page) => page.TextAsync("document.getElementById('facts').textContent");

    private static Task<string> ChecksAsync(BrowserPage page) => page.TextAsync("document.getElementById('checks').textContent");

    private async Task<(DemoConfig Config, AnvilChain Chain)> PublishOnchainAsync()
    {
        var chain = await AnvilChain.StartAsync();
        _running.Add(chain);
        var connection = await ChainConnection.SendingAsync(chain.Rpc, chain.Key, Cancel);
        var client = await RegistryClient.DeployAsync(connection, Cancel);
        var bankKey = _f.Bank.Keys.Keys[0];
        var bank = client.BankMessage(bankKey, new Uri("https://bank.example/jwks.json"));
        await client.RegisterBankAsync(bankKey, bank, _f.Bank.ApproveDirectory(bank), Cancel);
        using var program = LoadedProgram.Load(_f.ConfigPath, new PemFileKeyStore());
        var message = client.ProgramMessage(program.Public, connection.Sender, program.Signer.PublicKey, ChainMessages.BankId(bankKey));
        var (id, _) = await client.RegisterProgramAsync(message, CompactSignature.Sign(message.Preimage(), program.Signer), _f.Bank.ApproveProgram(message), Cancel);
        await client.PostAsync(id, _f.Publish(PublisherFixture.DayOne).Statement, _f.Bank.Keys, Cancel);
        return (Config with { RpcUrl = chain.Rpc.AbsoluteUri, Registry = client.Registry.Text }, chain);
    }

    [Fact]
    public async Task A_customer_signs_in_with_a_passkey_and_verifies_against_the_chain()
    {
        var (config, _) = await PublishOnchainAsync();
        var codes = await StartAsync(config, "cus_000001");
        var page = await OpenPageAsync();

        await RegisterAsync(page, codes[0]);
        (await ErrorAsync(page)).ShouldBeEmpty();
        (await MessageAsync(page)).ShouldBe("Verified: your balance is included and fully backed at Example Bank, N.A. as of Nov 23.");
        (await FactsAsync(page)).ShouldContain("1,250.00 USD");
        (await FactsAsync(page)).ShouldContain("cus_000001");
        (await FactsAsync(page)).ShouldNotContain("No chain");
        (await ChecksAsync(page)).ShouldContain("pass: chain.statement_match");
        (await ChecksAsync(page)).ShouldContain("pending_onchain: chain.finality");
        (await page.PasskeyCountAsync()).ShouldBe(1);
        // Scripts cannot read the session.
        (await page.TextAsync("document.cookie")).ShouldBeEmpty();

        // A reload keeps the session.
        await page.OpenAsync(Origin);
        (await MessageAsync(page)).ShouldStartWith("Verified:");

        await page.ClickAsync("#sign-out");
        (await page.EvaluateAsync("fetch('/pob/v1/me/proof').then(r => r.status)")).GetInt32().ShouldBe(401);
        (await FactsAsync(page)).ShouldBeEmpty();

        await page.ClickAsync("#sign-in");
        (await ErrorAsync(page)).ShouldBeEmpty();
        (await MessageAsync(page)).ShouldStartWith("Verified:");
        File.ReadAllText(config.CustomersFile).ShouldNotContain(codes[0]);
    }

    [Fact]
    public async Task A_statement_that_differs_onchain_is_shown_as_invalid()
    {
        var (config, _) = await PublishOnchainAsync();
        Directory.Delete(_f.Folders.PublicOut, recursive: true);
        Directory.Delete(_f.Folders.ProofsOut, recursive: true);
        Directory.Delete(_f.Folders.EscrowOut, recursive: true);
        _f.Publish(PublisherFixture.DayOne, ledger: [new("cus_000001", 1)]);
        var codes = await StartAsync(config, "cus_000001");
        var page = await OpenPageAsync();

        await RegisterAsync(page, codes[0]);
        (await MessageAsync(page)).ShouldBe("Could not verify today's proof.");
        (await FactsAsync(page)).ShouldNotContain("Balance");
        (await ChecksAsync(page)).ShouldContain("fail: chain.statement_match");
    }

    [Fact]
    public async Task Customers_see_only_their_own_balance()
    {
        _f.Publish(PublisherFixture.DayOne);
        var codes = await StartAsync(Config, "cus_000001", "cus_000003");
        var first = await OpenPageAsync();
        var second = await NewPageAsync((Browser)_running[^1]);
        await RegisterAsync(first, codes[0]);
        await RegisterAsync(second, codes[1]);

        (await FactsAsync(first)).ShouldContain("1,250.00 USD");
        (await FactsAsync(second)).ShouldContain("3,100.00 USD");
        (await FactsAsync(first)).ShouldContain("No chain and no witness was checked");
        foreach (var (page, customer) in new[] { (first, "cus_000001"), (second, "cus_000003") })
        {
            var account = Hex.Encode(TreeHash.Account(PublisherFixture.ProgramId, customer));
            foreach (var query in new[] { "", "?as_of=latest", $"?as_of={Uri.EscapeDataString(PublisherFixture.DayOne.Text)}", "?as_of=latest&customer_ref=cus_000002" })
            {
                (await page.TextAsync($"fetch('/pob/v1/me/proof{query}').then(r => r.json()).then(p => p.acct)")).ShouldBe(account);
            }
        }
        (await first.EvaluateAsync("fetch('/pob/v1/me/proof?as_of=yesterday').then(r => r.status)")).GetInt32().ShouldBe(400);
        foreach (var other in new[] { PublisherFixture.DayTwo.Text, "2026-11-01T00:00:00Z" })
        {
            (await first.EvaluateAsync($"fetch('/pob/v1/me/proof?as_of={Uri.EscapeDataString(other)}').then(r => r.status)")).GetInt32().ShouldBe(404);
        }
    }

    [Fact]
    public async Task Enrollment_codes_work_once()
    {
        _f.Publish(PublisherFixture.DayOne);
        var codes = await StartAsync(Config, "cus_000001");
        var page = await OpenPageAsync();
        await RegisterAsync(page, "wrong");
        (await ErrorAsync(page)).ShouldBe("The enrollment code is not valid.");
        await RegisterAsync(page, codes[0]);
        (await MessageAsync(page)).ShouldStartWith("Verified:");
        await page.ClickAsync("#sign-out");
        await RegisterAsync(page, codes[0]);
        (await ErrorAsync(page)).ShouldBe("The enrollment code is not valid.");
    }

    [Fact]
    public async Task Sign_in_needs_the_users_verification()
    {
        _f.Publish(PublisherFixture.DayOne);
        var codes = await StartAsync(Config, "cus_000001");
        var page = await OpenPageAsync();
        await RegisterAsync(page, codes[0]);
        await page.ClickAsync("#sign-out");

        // The server asks for verification, so a browser that skips it gets an answer the server refuses.
        (await SignInStatusAsync(page, "discouraged", verified: false)).ShouldBe(403);
        (await page.EvaluateAsync("fetch('/api/me').then(r => r.status)")).GetInt32().ShouldBe(401);
        (await SignInStatusAsync(page, "required", verified: true)).ShouldBe(204);
    }

    [Fact]
    public async Task Unknown_passkeys_cannot_sign_in()
    {
        _f.Publish(PublisherFixture.DayOne);
        await StartAsync(Config, "cus_000001");
        var page = await OpenPageAsync();
        await page.AddPasskeyAsync();
        await page.ClickAsync("#sign-in");
        (await ErrorAsync(page)).ShouldBe("The passkey could not be verified.");
        (await page.EvaluateAsync("fetch('/api/me').then(r => r.status)")).GetInt32().ShouldBe(401);
    }

    /// <summary>Signs in with a page script of our own, and returns the server's answer.</summary>
    private static async Task<int> SignInStatusAsync(BrowserPage page, string userVerification, bool verified)
    {
        await page.SetUserVerifiedAsync(verified);
        return (await page.EvaluateAsync($$"""
            (async () => {
              const post = (path, body) => fetch(path, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) });
              const options = await (await post('/api/signin/options', {})).json();
              const challenge = Uint8Array.from(atob(options.challenge.replaceAll('-', '+').replaceAll('_', '/')), c => c.charCodeAt(0));
              const c = await navigator.credentials.get({ publicKey: { challenge, rpId: options.rpId, userVerification: '{{userVerification}}' } });
              return (await post('/api/signin/verify', c.toJSON())).status;
            })()
            """)).GetInt32();
    }

    [Fact]
    public async Task Sessions_end_and_challenges_are_used_once()
    {
        _f.Publish(PublisherFixture.DayOne);
        var codes = await StartAsync(Config, "cus_000001");
        var page = await OpenPageAsync();
        await RegisterAsync(page, codes[0]);
        _f.Clock.Advance(SessionStore.SignedInLifetime);
        (await page.EvaluateAsync("fetch('/api/me').then(r => r.status)")).GetInt32().ShouldBe(401);

        // The browser answers a challenge, and the answer is sent twice.
        var statuses = await page.EvaluateAsync("""
            (async () => {
              const post = (path, body) => fetch(path, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) });
              const options = await (await post('/api/signin/options', {})).json();
              const bytes = t => Uint8Array.from(atob(t.replaceAll('-', '+').replaceAll('_', '/')), c => c.charCodeAt(0));
              const c = await navigator.credentials.get({ publicKey: { challenge: bytes(options.challenge), rpId: options.rpId, userVerification: 'required' } });
              const first = await post('/api/signin/verify', c.toJSON());
              const second = await post('/api/signin/verify', c.toJSON());
              return [first.status, second.status];
            })()
            """);
        statuses.EnumerateArray().Select(s => s.GetInt32()).ShouldBe([204, 400]);
    }

    [Fact]
    public async Task A_started_ceremony_expires()
    {
        _f.Publish(PublisherFixture.DayOne);
        var codes = await StartAsync(Config, "cus_000001");
        using var started = await PostAsync("/api/register/options", new JsonObject { ["code"] = codes[0] });
        started.StatusCode.ShouldBe(HttpStatusCode.OK);
        var options = JsonNode.Parse(await started.Content.ReadAsStringAsync(Cancel))!;
        options["pubKeyCredParams"]!.AsArray().Single()!["alg"]!.GetValue<int>().ShouldBe(-7);
        options["authenticatorSelection"]!["userVerification"]!.GetValue<string>().ShouldBe("required");
        options["user"]!.ToJsonString().ShouldNotContain("cus_");
        var cookie = started.Headers.GetValues("Set-Cookie").Single();
        cookie.ShouldContain("httponly", Case.Insensitive);
        cookie.ShouldContain("samesite=strict", Case.Insensitive);

        _f.Clock.Advance(SessionStore.CeremonyLifetime);
        var fake = new JsonObject
        {
            ["id"] = "AA",
            ["rawId"] = "AA",
            ["type"] = "public-key",
            ["response"] = new JsonObject { ["attestationObject"] = "AA", ["clientDataJSON"] = "AA" },
        };
        using var late = await PostAsync("/api/register/verify", fake, cookie.Split(';')[0]);
        late.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await late.Content.ReadAsStringAsync(Cancel)).ShouldContain("Start the registration again");
    }

    [Fact]
    public async Task Forged_answers_are_refused()
    {
        _f.Publish(PublisherFixture.DayOne);
        var codes = await StartAsync(Config, "cus_000001");
        using var registration = await PostAsync("/api/register/options", new JsonObject { ["code"] = codes[0] });
        var attestation = new JsonObject
        {
            ["id"] = "AA",
            ["rawId"] = "AA",
            ["type"] = "public-key",
            ["response"] = new JsonObject { ["attestationObject"] = "oA", ["clientDataJSON"] = "e30" },
        };
        using var registered = await PostAsync("/api/register/verify", attestation, CookieOf(registration));
        registered.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var signIn = await PostAsync("/api/signin/options", []);
        var assertion = new JsonObject
        {
            ["id"] = "AA",
            ["rawId"] = "AA",
            ["type"] = "public-key",
            ["response"] = new JsonObject { ["authenticatorData"] = "AA", ["clientDataJSON"] = "e30", ["signature"] = "AA", ["userHandle"] = "AA" },
        };
        using var signedIn = await PostAsync("/api/signin/verify", assertion, CookieOf(signIn));
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var without = await PostAsync("/api/signin/verify", assertion);
        without.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Other_hosts_and_origins_are_refused()
    {
        _f.Publish(PublisherFixture.DayOne);
        await StartAsync(Config);
        using var rebinding = await _http.GetAsync($"http://127.0.0.1:{_port}/", Cancel);
        rebinding.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        foreach (var origin in new[] { "http://evil.example", null })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{Origin}/api/signin/options") { Content = JsonContent.Create(new JsonObject()) };
            if (origin is not null)
            {
                request.Headers.Add("Origin", origin);
            }
            using var response = await _http.SendAsync(request, Cancel);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }
    }

    [Fact]
    public async Task Pages_and_public_files_are_served_with_security_headers()
    {
        _f.Publish(PublisherFixture.DayOne);
        await StartAsync(Config with { RpcUrl = "http://127.0.0.1:8545/path", Registry = "0x" + new string('1', 40), BankJwksUrl = "https://bank.example/jwks.json" });
        using var page = await _http.GetAsync($"{Origin}/", Cancel);
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        var policy = page.Headers.GetValues("Content-Security-Policy").Single();
        policy.ShouldContain("default-src 'none'; script-src 'self'");
        policy.ShouldContain("connect-src 'self' http://127.0.0.1:8545 https://bank.example;");
        page.Headers.GetValues("X-Content-Type-Options").Single().ShouldBe("nosniff");

        using var statement = await _http.GetAsync($"{Origin}/public/statements/0.jws", Cancel);
        statement.Content.Headers.ContentType!.MediaType.ShouldBe("application/jose");
        (await statement.Content.ReadAsStringAsync(Cancel)).ShouldBe(_f.Read("statements", "0.jws"));
        // Private folders are next to the public one.
        foreach (var path in new[] { "/public/../../../proofs/acme-pay-checking/0", "/public/%2e%2e/%2e%2e/%2e%2e/customers.json", "/customers.json", "/api/me", "/pob/v1/me/proof" })
        {
            using var response = await _http.GetAsync(new Uri($"{Origin}{path}", new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }), Cancel);
            ((int)response.StatusCode).ShouldBeInRange(400, 404, path);
        }
        using var config = await _http.GetAsync($"{Origin}/api/config", Cancel);
        (await config.Content.ReadAsStringAsync(Cancel)).ShouldContain("acme-pay-checking");
    }

    [Fact]
    public async Task A_new_customer_without_a_proof_is_told_so()
    {
        var codes = await StartAsync(Config, "cus_000009");
        var page = await OpenPageAsync();
        await RegisterAsync(page, codes[0]);
        (await ErrorAsync(page)).ShouldBe("/pob/v1/me/proof?as_of=latest is missing.");
        _f.Publish(PublisherFixture.DayOne);
        await page.OpenAsync(Origin);
        (await ErrorAsync(page)).ShouldBe("/pob/v1/me/proof?as_of=latest is missing.");
    }

    [Fact]
    public void Too_many_sessions_are_refused_until_some_end()
    {
        var sessions = new SessionStore(_f.Clock, new SystemEntropySource());
        for (var i = 0; i < SessionStore.MaxSessions; i++)
        {
            sessions.Start(SessionStore.CeremonyLifetime, s => s).ShouldNotBeNull();
        }
        sessions.Start(SessionStore.CeremonyLifetime, s => s).ShouldBeNull();
        _f.Clock.Advance(SessionStore.CeremonyLifetime);
        var token = sessions.Start(SessionStore.CeremonyLifetime, s => s);
        sessions.Find(token).ShouldNotBeNull();
        sessions.Take(token).ShouldNotBeNull();
        sessions.Find(token).ShouldBeNull();
        sessions.Take(null).ShouldBeNull();
    }

    [Fact]
    public void Customers_are_stored_without_anything_that_signs_in()
    {
        var path = Path.Combine(_f.Root, "store", "customers.json");
        var store = CustomerStore.Open(path, new SystemEntropySource());
        var code = store.Enroll("cus_000001");
        code.Length.ShouldBe(22);
        File.ReadAllText(path).ShouldNotContain(code);
        store.FindByCode(code)!.CustomerRef.ShouldBe("cus_000001");
        store.AddPasskey("cus_000002", code, new Passkey([1], [2], 0)).ShouldBeFalse();
        store.AddPasskey("cus_000001", "other", new Passkey([1], [2], 0)).ShouldBeFalse();
        store.AddPasskey("cus_000001", code, new Passkey([1], [2], 0)).ShouldBeTrue();
        store.FindByCode(code).ShouldBeNull();
        store.UpdateCounter([1], 7);
        store.UpdateCounter([9], 7);

        var reopened = CustomerStore.Open(path, new SystemEntropySource());
        reopened.FindPasskey([1])!.Value.Passkey.SignCount.ShouldBe(7u);
        reopened.FindPasskey([2]).ShouldBeNull();
        var handle = reopened.Find("cus_000001")!.UserHandle;
        var second = reopened.Enroll("cus_000001");
        reopened.Find("cus_000001")!.UserHandle.ShouldBe(handle);
        // The same passkey cannot be added twice.
        reopened.AddPasskey("cus_000001", second, new Passkey([1], [2], 0)).ShouldBeFalse();
        Should.Throw<PobException>(() => reopened.Enroll("a|b")).Code.ShouldBe(ErrorCodes.LedgerFormat);
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(path).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        foreach (var bad in new[] { "{", "null", "{}" })
        {
            File.WriteAllText(path, bad);
            Should.Throw<PobException>(() => CustomerStore.Open(path, new SystemEntropySource())).Code.ShouldBe(ErrorCodes.FormatJson);
        }
    }

    [Fact]
    public void Configurations_are_read_strictly()
    {
        var path = Path.Combine(_f.Root, "demo.json");
        string Json(string more) => $$"""{"program_id":"p","public_dir":"public","proofs_dir":"proofs","customers_file":"c.json"{{more}}}""";
        File.WriteAllText(path, Json(""));
        DemoConfig.Load(path).CustomersFile.ShouldBe(Path.Combine(_f.Root, "c.json"));
        File.WriteAllText(path, Json(",\"rpc_url\":\"http://127.0.0.1:1\",\"registry\":\"0x\",\"bank_jwks_url\":\"https://bank.example\""));
        DemoConfig.Load(path).RpcUrl.ShouldBe("http://127.0.0.1:1");
        foreach (var bad in new[] { "{", "null", "{}", Json(",\"x\":1"), Json(",\"rpc_url\":\"http://x\""), Json(",\"bank_jwks_url\":\"ftp://x\""), Json(",\"bank_jwks_url\":\"x\"") })
        {
            File.WriteAllText(path, bad);
            Should.Throw<PobException>(() => DemoConfig.Load(path)).Code.ShouldBe(ErrorCodes.FormatJson, bad);
        }
    }

    [Fact]
    public async Task The_program_enrolls_serves_and_explains_its_usage()
    {
        _f.Publish(PublisherFixture.DayOne);
        var path = Path.Combine(_f.Root, "demo.json");
        await File.WriteAllTextAsync(path, """{"program_id":"acme-pay-checking","public_dir":"public","proofs_dir":"proofs","customers_file":"c.json"}""", Cancel);
        var enrolled = await RunProgramAsync("enroll", "--config", path, "--customer-ref", "cus_000001");
        enrolled.Exit.ShouldBe(0);
        CustomerStore.Open(Path.Combine(_f.Root, "c.json"), new SystemEntropySource()).FindByCode(enrolled.Output.Trim())!.CustomerRef.ShouldBe("cus_000001");

        (await RunProgramAsync()).Exit.ShouldBe(64);
        (await RunProgramAsync("serve", "--config", path, "--port", "0")).Exit.ShouldBe(64);
        (await RunProgramAsync("serve", "--config", path + ".none", "--port", "1")).Exit.ShouldBe(64);
        (await RunProgramAsync("enroll", "--config", path, "--customer-ref", "a|b")).Exit.ShouldBe(3);

        using var server = StartProgram("serve", "--config", path, "--port", $"{_port}");
        try
        {
            (await server.StandardOutput.ReadLineAsync(Cancel)).ShouldBe($"Open {Origin}");
            using var page = await _http.GetAsync(Origin, Cancel);
            page.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally
        {
            server.Kill();
            await server.WaitForExitAsync(Cancel);
        }
    }

    private static Process StartProgram(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { Path.Combine(AppContext.BaseDirectory, "Pob.DemoApp.dll") }.Concat(args))
        {
            start.ArgumentList.Add(argument);
        }
        return Process.Start(start)!;
    }

    private static async Task<(int Exit, string Output)> RunProgramAsync(params string[] args)
    {
        using var process = StartProgram(args);
        var output = process.StandardOutput.ReadToEndAsync(Cancel);
        var error = process.StandardError.ReadToEndAsync(Cancel);
        await process.WaitForExitAsync(Cancel);
        await error;
        return (process.ExitCode, await output);
    }

    private async Task<HttpResponseMessage> PostAsync(string path, JsonObject body, string? cookie = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Origin + path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Add("Origin", Origin);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }
        return await _http.SendAsync(request, Cancel);
    }

    private static string CookieOf(HttpResponseMessage response) => response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
