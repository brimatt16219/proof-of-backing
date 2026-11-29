using Pob.Core.Crypto;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Publisher.Tests;

namespace Pob.Cli.Tests;

public sealed class WitnessCommandTests : IDisposable
{
    private readonly PublisherFixture _f = new();
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public WitnessCommandTests()
    {
        using var key = EcdsaSigner.Generate();
        key.WritePrivatePem(At("w1.private.pem"));
        File.WriteAllBytes(At("w1.jwks.json"), new Jwks([key.PublicKey]).ToCanonicalJson());
        _f.SaveConfig(_f.Config with { Witnesses = [new WitnessFile("w1", "w1.jwks.json")] });
        _f.Publish(PublisherFixture.DayOne);
    }

    public void Dispose()
    {
        _f.Dispose();
        _output.Dispose();
        _error.Dispose();
    }

    private string At(string name) => Path.Combine(_f.Root, name);

    private Task<int> Run(params string[] args) => PobApp.RunAsync(args, new CliContext(_output, _error, _f.Clock, new SystemEntropySource()));

    private Task<int> Cosign() => Run(
        "witness", "cosign", "--public-dir", _f.Folders.PublicOut, "--program", PublisherFixture.ProgramId, "--state", At("state.json"),
        "--key", At("w1.private.pem"), "--id", "w1", "--out", _f.Folders.PublicOut, "--evidence-out", At("evidence"));

    private Task<int> Verify(params string[] more) =>
        Run(["verify", "log", "--program", PublisherFixture.ProgramId, "--public-dir", _f.Folders.PublicOut, .. more]);

    [Fact]
    public async Task Cosigning_satisfies_the_quorum()
    {
        (await Verify("--quorum", "1")).ShouldBe(3);
        (await Cosign()).ShouldBe(0, _error.ToString());
        (await Verify("--quorum", "1")).ShouldBe(0, _output.ToString());
        (await Cosign()).ShouldBe(0);
        _output.ToString().ShouldContain("was co-signed before");
    }

    [Fact]
    public async Task Split_view_writes_evidence_that_can_be_checked()
    {
        (await Cosign()).ShouldBe(0);
        Directory.Delete(_f.Folders.PublicOut, recursive: true);
        Directory.Delete(_f.Folders.ProofsOut, recursive: true);
        Directory.Delete(_f.Folders.EscrowOut, recursive: true);
        _f.Publish(PublisherFixture.DayOne, ledger: [new("cus_000001", 1)]);

        (await Cosign()).ShouldBe(3);
        _error.ToString().ShouldContain("error witness.refused: ");

        var evidence = Path.Combine(At("evidence"), $"fork-{PublisherFixture.ProgramId}-0.json");
        var keys = Path.Combine(_f.ProgramFolder, "keys", "fintech.jwks.json");
        (await Run("witness", "check-evidence", "--evidence", evidence, "--fintech-jwks", keys)).ShouldBe(0, _error.ToString());
        _output.ToString().ShouldContain("Proven");

        using var other = EcdsaSigner.Generate();
        await File.WriteAllBytesAsync(At("other.json"), new Jwks([other.PublicKey]).ToCanonicalJson(), TestContext.Current.CancellationToken);
        (await Run("witness", "check-evidence", "--evidence", evidence, "--fintech-jwks", At("other.json"))).ShouldBe(3);
    }

    [Fact]
    public async Task Evidence_from_a_stopped_run_is_kept()
    {
        (await Cosign()).ShouldBe(0);
        Directory.Delete(_f.Folders.PublicOut, recursive: true);
        Directory.Delete(_f.Folders.ProofsOut, recursive: true);
        Directory.Delete(_f.Folders.EscrowOut, recursive: true);
        _f.Publish(PublisherFixture.DayOne, ledger: [new("cus_000001", 1)]);
        Directory.CreateDirectory(At("evidence"));
        var path = Path.Combine(At("evidence"), $"fork-{PublisherFixture.ProgramId}-0.json");
        await File.WriteAllTextAsync(path, "earlier", TestContext.Current.CancellationToken);

        (await Cosign()).ShouldBe(3);
        (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).ShouldBe("earlier");
    }

    [Fact]
    public async Task Negative_numbers_are_usage_errors()
    {
        (await Verify("--quorum", "-1")).ShouldBe(64);
        (await Verify("--from-seq", "-1")).ShouldBe(64);
    }
}
