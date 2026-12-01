using System.Text;
using System.Text.Json.Nodes;
using Pob.Cli.Vectors;
using Pob.Core;
using Pob.Core.Crypto;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Reports;

namespace Pob.Cli.Tests;

/// <summary>The committed test vectors, and the commands that create and check them.</summary>
public sealed class VectorTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pob-vectors-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The vectors in the repository.</summary>
    internal static string Committed
    {
        get
        {
            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "ProofOfBacking.slnx")))
            {
                folder = folder.Parent;
            }
            return Path.Combine(folder.ShouldNotBeNull().FullName, "spec", "test-vectors");
        }
    }

    internal static VectorCase[] CommittedCases() =>
        [.. Directory.GetDirectories(Path.Combine(Committed, "cases")).Order(StringComparer.Ordinal).Select(VectorCase.Load)];

    private static async Task<(int Exit, string Output, string Error)> Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await PobApp.RunAsync(args, new CliContext(output, error, TimeProvider.System, new SystemEntropySource()), Cancel);
        return (exit, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task Committed_vectors_check()
    {
        var (exit, output, error) = await Run("vectors", "check", "--dir", Committed);
        exit.ShouldBe(0, output + error);
        output.ShouldContain("Problems: 0");
    }

    [Fact]
    public async Task Committed_names_tell_the_status()
    {
        foreach (var vector in CommittedCases())
        {
            var report = await vector.VerifyAsync(Cancel);
            vector.Name.Split('-')[0].ShouldBe(report.Status switch
            {
                ReportStatus.Pass => "valid",
                ReportStatus.Warn => "warn",
                ReportStatus.Fail => "fail",
                _ => "invalid",
            }, vector.Name);
            VerificationReport.Parse(report.ToCanonicalJson()).Status.ShouldBe(report.Status);
        }
    }

    /// <summary>Creating the vectors again gives the same values, except for signatures and what covers them.</summary>
    [Fact]
    public async Task Generation_is_deterministic_apart_from_signatures()
    {
        CopyFolder(Path.Combine(Committed, "keys"), Path.Combine(_root, "keys"));
        (await Run("vectors", "generate", "--out", _root)).Exit.ShouldBe(0);
        (await Run("vectors", "check", "--dir", _root)).Exit.ShouldBe(0);

        var committed = CommittedCases();
        Directory.GetDirectories(Path.Combine(_root, "cases")).Select(Path.GetFileName).Order(StringComparer.Ordinal).ShouldBe(committed.Select(c => c.Name));
        foreach (var expected in committed)
        {
            var actual = VectorCase.Load(Path.Combine(_root, "cases", expected.Name));
            (actual with { Files = expected.Files }).ShouldBe(expected);
            actual.Files.Keys.Order(StringComparer.Ordinal).ShouldBe(expected.Files.Keys.Order(StringComparer.Ordinal));
            foreach (var file in new[] { VectorFiles.Ledger, VectorFiles.Program, VectorFiles.FintechKeys, VectorFiles.BankKeys }.Where(expected.Files.ContainsKey))
            {
                actual.Files[file].ShouldBe(expected.Files[file], $"{expected.Name}/{file}");
            }
            Stable(actual, VectorFiles.ExpectedReport, "statement_id").ShouldBe(Stable(expected, VectorFiles.ExpectedReport, "statement_id"), expected.Name);
            if (expected.HasLedger)
            {
                Stable(actual, VectorFiles.Expected, "statement_id", "entry_hash").ShouldBe(Stable(expected, VectorFiles.Expected, "statement_id", "entry_hash"), expected.Name);
            }
        }

        var again = await Run("vectors", "generate", "--out", _root);
        again.Exit.ShouldBe(3);
        again.Error.ShouldContain("publish.exists");
    }

    private static string Stable(VectorCase vector, string file, params string[] changing)
    {
        var json = JsonNode.Parse(vector.Files[file])!.AsObject();
        foreach (var name in changing)
        {
            json.Remove(name);
        }
        return json.ToJsonString();
    }

    [Fact]
    public async Task New_keys_are_created_when_there_are_none()
    {
        (await Run("vectors", "generate", "--out", _root)).Exit.ShouldBe(0);
        Directory.GetFiles(Path.Combine(_root, "keys")).Length.ShouldBe(5);
        (await Run("vectors", "check", "--dir", _root)).Exit.ShouldBe(0);
    }

    [Theory]
    [InlineData("ledger.csv", "310000", "310001")]
    [InlineData("expected.json", "\"tree_size\": 4", "\"tree_size\": 8")]
    [InlineData("expected-report.json", "\"status\": \"PASS\"", "\"status\": \"WARN\"")]
    [InlineData("proof.json", "\"balance\":\"125000\"", "\"balance\":\"125001\"")]
    [InlineData("proof.json", "\"leaf_index\":", " \"leaf_index\":")]
    [InlineData("program.public.json", "Acme Pay", "Other Pay")]
    [InlineData("case.json", "\"quorum\": 0", "\"quorum\": 1")]
    [InlineData("case.json", "T07:30:00", "T07:30:01")]
    [InlineData("escrow.json", "\"nonce\":\"", "\"nonce\":\"AAAA")]
    [InlineData("statement.jws", ".", "..")]
    public async Task Any_change_is_found(string file, string from, string to)
    {
        var path = CopyCase("valid-three-customers", file);
        var text = await File.ReadAllTextAsync(path, Cancel);
        text.ShouldContain(from);
        await File.WriteAllTextAsync(path, text.Replace(from, to, StringComparison.Ordinal), Cancel);
        var (exit, output, error) = await Run("vectors", "check", "--dir", _root, "--json");
        exit.ShouldBe(3, error);
        JsonNode.Parse(output)!["problems"]!.AsArray().Count.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Another_days_escrow_is_found()
    {
        var path = CopyCase("valid-three-customers", "escrow.json");
        File.Copy(Path.Combine(Committed, "cases", "valid-padded-tree", "escrow.json"), path, overwrite: true);
        (await Run("vectors", "check", "--dir", _root)).Output.ShouldContain("escrow bundle differs");
    }

    [Theory]
    [InlineData("expected-report.json")]
    [InlineData("expected.json")]
    [InlineData("proof.json")]
    [InlineData("escrow.json")]
    [InlineData("case.json")]
    public async Task Missing_files_are_found(string file)
    {
        File.Delete(CopyCase("valid-three-customers", file));
        (await Run("vectors", "check", "--dir", _root)).Exit.ShouldBe(3);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"name\":1}")]
    public async Task Malformed_case_files_are_reported(string json)
    {
        await File.WriteAllTextAsync(CopyCase("valid-three-customers", "case.json"), json, Cancel);
        var (exit, _, error) = await Run("vectors", "check", "--dir", _root);
        exit.ShouldBe(3);
        error.ShouldContain("format.schema");
    }

    [Fact]
    public async Task Empty_or_missing_folders_are_reported()
    {
        (await Run("vectors", "check", "--dir", Path.Combine(_root, "none"))).Exit.ShouldBe(64);
        CopyFolder(Path.Combine(Committed, "keys"), Path.Combine(_root, "keys"));
        Directory.CreateDirectory(Path.Combine(_root, "cases"));
        (await Run("vectors", "check", "--dir", _root)).Error.ShouldContain("no test vectors");
    }

    [Fact]
    public async Task Item_totals_that_overflow_are_reported_in_onchain_checks()
    {
        using var keys = VectorKeys.Open(Committed);
        var vector = CommittedCases().Single(v => v.Name == "valid-onchain");
        const string path = "public/statements/0.jws";
        var statement = Statement.Parse(JwsCompact.Parse(vector.Text(path)).PayloadBytes);
        var huge = new ReconcilingItem("other", true, Amount.MaxValue, "x");
        var changed = statement with { Reconciliation = statement.Reconciliation with { Items = [huge, huge] } };
        var files = new Dictionary<string, byte[]>(vector.Files) { [path] = Encoding.ASCII.GetBytes(PobJws.Sign(JwsTypes.Statement, changed.ToCanonicalJson(), keys.Fintech)) };
        var report = await (vector with { Files = files }).VerifyAsync(Cancel);
        report.Checks.Single(c => c.Outcome == CheckOutcome.Fail).Id.ShouldBe("statement.format");
    }

    [Fact]
    public void Every_public_document_is_private_data_free()
    {
        foreach (var vector in CommittedCases().Where(v => v.HasLedger))
        {
            var refs = LedgerCsv.Parse(vector.Files[VectorFiles.Ledger]).Select(e => e.CustomerRef).ToArray();
            foreach (var file in new[] { VectorFiles.Statement, VectorFiles.Checkpoint, VectorFiles.Program })
            {
                var text = vector.Text(file);
                var payloads = text.Split('.').Select(p => Base64UrlStrict.TryDecode(p, out var bytes) ? Encoding.UTF8.GetString(bytes) : p);
                refs.ShouldAllBe(r => !text.Contains(r, StringComparison.Ordinal) && !payloads.Any(p => p.Contains(r, StringComparison.Ordinal)));
            }
        }
    }

    private string CopyCase(string name, string file)
    {
        CopyFolder(Path.Combine(Committed, "keys"), Path.Combine(_root, "keys"));
        CopyFolder(Path.Combine(Committed, "cases", name), Path.Combine(_root, "cases", name));
        return Path.Combine(_root, "cases", name, file);
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var path in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, path));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(path, target);
        }
    }
}
