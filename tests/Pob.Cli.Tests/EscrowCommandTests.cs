using System.Security.Cryptography;
using Pob.Core.Crypto;
using Pob.Core.Formats;
using Pob.Core.Reports;
using Pob.Publisher.Tests;

namespace Pob.Cli.Tests;

public sealed class EscrowCommandTests : IDisposable
{
    private readonly PublisherFixture _f = new();
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public EscrowCommandTests()
    {
        WriteKey("escrow.private.pem", _f.EscrowKey);
        _f.Publish(PublisherFixture.DayOne);
    }

    public void Dispose()
    {
        _f.Dispose();
        _output.Dispose();
        _error.Dispose();
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string At(string name) => Path.Combine(_f.Root, name);

    private void WriteKey(string name, ECDiffieHellman key)
    {
        File.WriteAllText(At(name), key.ExportPkcs8PrivateKeyPem());
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(At(name), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private string Bundle => Path.Combine(_f.Folders.EscrowOut, PublisherFixture.ProgramId, "0.escrow.json");

    private Task<int> Open(string key = "escrow.private.pem", params string[] more) => PobApp.RunAsync(
        ["escrow", "open", "--bundle", Bundle, "--key", At(key), "--public-dir", _f.Folders.PublicOut, "--out", At("restored"), .. more],
        new CliContext(_output, _error, _f.Clock, new SystemEntropySource()));

    [Fact]
    public async Task Balances_are_restored_to_a_ledger_file()
    {
        (await Open()).ShouldBe(0, _error.ToString());
        _output.ToString().ShouldContain("PASS     escrow.root_match");
        _output.ToString().ShouldContain("Restored 3 balances");
        LedgerCsv.Parse(await File.ReadAllBytesAsync(At("restored/ledger.csv"), Cancel)).ShouldBe(PublisherFixture.Ledger);
        VerificationReport.Parse(await File.ReadAllBytesAsync(At("restored/report.json"), Cancel)).Status.ShouldBe(ReportStatus.Pass);
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(At("restored/ledger.csv")).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        (await Open()).ShouldBe(3);
        _error.ToString().ShouldContain("publish.exists");
    }

    [Fact]
    public async Task Nothing_is_written_when_a_check_fails()
    {
        using var other = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        WriteKey("other.pem", other);
        (await Open("other.pem")).ShouldBe(3);
        _output.ToString().ShouldContain("FAIL     escrow.decrypt");
        _output.ToString().ShouldContain("was not written");
        Directory.Exists(At("restored")).ShouldBeFalse();
    }

    [Fact]
    public async Task Bad_inputs_are_reported()
    {
        (await Open("escrow.private.pem", "--rpc", "http://127.0.0.1:1/")).ShouldBe(64);
        (await Open("escrow.private.pem", "--registry", "0x" + new string('1', 40))).ShouldBe(64);
        (await Open("missing.pem")).ShouldBe(64);
        await File.WriteAllTextAsync(Bundle, "{}", Cancel);
        (await Open()).ShouldBe(3);
        Directory.Exists(At("restored")).ShouldBeFalse();
    }
}
