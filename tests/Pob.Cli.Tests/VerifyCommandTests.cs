using System.Net;
using System.Security.Cryptography;
using Pob.Core;
using Pob.Core.Crypto;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Tree;
using Pob.Publisher.Tests;

namespace Pob.Cli.Tests;

public sealed class VerifyCommandTests : IDisposable
{
    private readonly PublisherFixture _f = new();
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public void Dispose()
    {
        _f.Dispose();
        _output.Dispose();
        _error.Dispose();
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string At(string name) => Path.Combine(_f.Root, name);

    private async Task<(int Exit, string Output)> Run(params string[] args)
    {
        _output.GetStringBuilder().Clear();
        _error.GetStringBuilder().Clear();
        var exit = await PobApp.RunAsync(args, new CliContext(_output, _error, _f.Clock, new SystemEntropySource()));
        return (exit, _output.ToString());
    }

    private string StatementFile => Path.Combine(_f.ProgramFolder, "statements", "0.jws");

    private Task<(int Exit, string Output)> Statement(params string[] more) => Run(["verify", "statement", "--statement", StatementFile, .. more]);

    private Task<(int Exit, string Output)> Proof(params string[] more) => Run(
    [
        "verify", "proof", "--proof",
        Path.Combine(_f.Folders.ProofsOut, PublisherFixture.ProgramId, "0", $"{Hex.Encode(TreeHash.Account(PublisherFixture.ProgramId, "cus_000001"))}.json"),
        "--customer-ref", "cus_000001", "--public-dir", _f.Folders.PublicOut, .. more,
    ]);

    private async Task<(int Exit, string Output)> Audit(ECDiffieHellman? key = null, params string[] more)
    {
        File.Delete(At("escrow.private.pem"));
        await File.WriteAllTextAsync(At("escrow.private.pem"), (key ?? _f.EscrowKey).ExportPkcs8PrivateKeyPem(), Cancel);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(At("escrow.private.pem"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        var bundle = Path.Combine(_f.Folders.EscrowOut, PublisherFixture.ProgramId, "0.escrow.json");
        return await Run(["audit", "--escrow", bundle, "--key", At("escrow.private.pem"), "--public-dir", _f.Folders.PublicOut, .. more]);
    }

    private string OtherKeys()
    {
        using var other = EcdsaSigner.Generate();
        File.WriteAllBytes(At("other.jwks.json"), new Jwks([other.PublicKey]).ToCanonicalJson());
        return At("other.jwks.json");
    }

    [Fact]
    public async Task Statement_is_verified_with_the_files_next_to_it()
    {
        _f.Publish(PublisherFixture.DayOne);
        var (exit, output) = await Statement();
        exit.ShouldBe(0, _error.ToString());
        output.ShouldContain("Program: acme-pay-checking");
        output.ShouldContain("PASS     attestation.signature");
        output.ShouldContain("Coverage: 10000 bps");

        (exit, output) = await Statement("--bank-jwks", OtherKeys());
        exit.ShouldBe(3);
        output.ShouldContain("FAIL     attestation.signature");
        (await Statement("--fintech-jwks", OtherKeys())).Output.ShouldContain("Program: unknown");
    }

    [Fact]
    public async Task Statement_can_be_moved_when_its_files_are_named()
    {
        _f.Publish(PublisherFixture.DayOne);
        File.Copy(StatementFile, At("moved.jws"));
        (await Run("verify", "statement", "--statement", At("moved.jws"))).Exit.ShouldBe(64);
        (await Run(
            "verify", "statement", "--statement", At("moved.jws"), "--program-public", Path.Combine(_f.ProgramFolder, "program.public.json"),
            "--fintech-jwks", Path.Combine(_f.ProgramFolder, "keys", "fintech.jwks.json"), "--bank-jwks", At("bank.jwks.json"))).Exit.ShouldBe(0, _error.ToString());
    }

    [Fact]
    public async Task Exit_codes_follow_the_report()
    {
        _f.Publish(PublisherFixture.DayOne, ledger: [new("cus_000001", 435043)]);
        (await Statement()).Exit.ShouldBe(1);
        (await Statement("--warn-floor-bps", "10000")).Exit.ShouldBe(2);
        (await Statement("--max-reconciling-bps", "0")).Output.ShouldContain("WARN     policy.local");
        (await Statement("--warn-floor-bps", "10001")).Exit.ShouldBe(64);
        (await Statement("--max-reconciling-bps", "-1")).Exit.ShouldBe(64);
        (await Run("verify", "log", "--program", PublisherFixture.ProgramId, "--public-dir", _f.Folders.PublicOut, "--warn-floor-bps", "10000")).Exit.ShouldBe(2);
    }

    [Fact]
    public async Task Statement_can_be_read_from_a_web_address()
    {
        _f.Publish(PublisherFixture.DayOne);
        using var host = new StaticHost(_f.Folders.PublicOut);
        var address = $"{host.Address}programs/{PublisherFixture.ProgramId}/";
        (await Run("verify", "statement", "--statement", $"{address}statements/0.jws")).Exit.ShouldBe(0, _error.ToString());
        (await Proof("--bank-jwks", $"{address}keys/bank.jwks.json")).Exit.ShouldBe(0, _error.ToString());
        (await Run("verify", "statement", "--statement", $"{address}statements/9.jws")).Exit.ShouldBe(3);
        _error.ToString().ShouldContain("public.missing");
    }

    [Fact]
    public async Task Proof_shows_the_balance_and_the_bank()
    {
        _f.Publish(PublisherFixture.DayOne);
        var (exit, output) = await Proof();
        exit.ShouldBe(0, _error.ToString());
        output.ShouldContain("Balance: 125000 USD (minor units) at Acme Pay");
        output.ShouldContain("Bank:    Example Bank, N.A.");
        output.ShouldContain("Note:    No chain and no witness was checked");

        (exit, output) = await Proof("--bank-jwks", OtherKeys());
        exit.ShouldBe(3);
        output.ShouldNotContain("Balance:");
    }

    [Fact]
    public async Task Proof_options_are_checked()
    {
        _f.Publish(PublisherFixture.DayOne);
        (await Proof("--rpc", "http://127.0.0.1:1/")).Exit.ShouldBe(64);
        (await Proof("--quorum", "-1")).Exit.ShouldBe(64);
        (await Proof("--quorum", "1")).Output.ShouldContain("FAIL     log.witness_quorum");
    }

    [Fact]
    public async Task Audit_checks_everything_and_lists_items()
    {
        var items = new ReconcilingItemsFile(PublisherFixture.ProgramId, PublisherFixture.DayOne, [new ReconcilingItem("pending_ach_credit", true, new Amount(43), "ACH file 7")]);
        _f.Publish(PublisherFixture.DayOne, ledger: [new("cus_000001", 435043), new("cus_000002", -1)], items: items);
        var (exit, output) = await Audit();
        exit.ShouldBe(0, _error.ToString());
        output.ShouldContain("PASS     escrow.root_match");
        output.ShouldContain("PASS     reconcile.math");
        output.ShouldContain("Customers:     2");
        output.ShouldContain("Receivables:   1");
        output.ShouldContain("Ask evidence:  pending_ach_credit +43 ACH file 7");
        output.ShouldNotContain("cus_");
        (await Audit(null, "--bank-jwks", OtherKeys())).Exit.ShouldBe(3);
    }

    [Fact]
    public async Task Audit_reports_a_shortfall_and_a_wrong_key()
    {
        _f.Publish(PublisherFixture.DayOne, ledger: [new("cus_000001", 500000)]);
        (await Audit()).Exit.ShouldBe(2);
        using var other = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var (exit, output) = await Audit(other);
        exit.ShouldBe(3);
        output.ShouldNotContain("Customers:");
        output.ShouldContain("Liabilities:");
    }

    /// <summary>Serves a folder on the local machine.</summary>
    private sealed class StaticHost : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly string _folder;

        public StaticHost(string folder)
        {
            _folder = folder;
            using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                Address = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}/";
            }
            _listener.Prefixes.Add(Address);
            _listener.Start();
            _ = ServeAsync();
        }

        public string Address { get; }

        public void Dispose() => _listener.Close();

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext request;
                try
                {
                    request = await _listener.GetContextAsync();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }
                var path = Path.Combine(_folder, request.Request.Url!.AbsolutePath.TrimStart('/'));
                if (File.Exists(path))
                {
                    await request.Response.OutputStream.WriteAsync(await File.ReadAllBytesAsync(path));
                }
                else
                {
                    request.Response.StatusCode = 404;
                }
                request.Response.Close();
            }
        }
    }
}
