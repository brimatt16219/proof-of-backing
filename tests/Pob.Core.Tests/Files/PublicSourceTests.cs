using System.Net;
using System.Net.Sockets;
using System.Text;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Reports;

namespace Pob.Core.Tests.Files;

public sealed class PublicSourceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pob-public-").FullName;
    private readonly HttpClient _client = PublicSource.CreateClient();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _client.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Folder_source_reads_files_of_one_program()
    {
        Directory.CreateDirectory(Path.Combine(_root, "programs", "p", "log", "entries"));
        await File.WriteAllTextAsync(Path.Combine(_root, "programs", "p", "log", "entries", "3.json"), "x", Cancel);
        var source = PublicSource.OpenProgram(_root, "p", _client);

        Encoding.UTF8.GetString(await source.ReadAsync(PublicPaths.Entry(3), Cancel)).ShouldBe("x");
        (await source.TryReadAsync(PublicPaths.Entry(4), Cancel)).ShouldBeNull();
        (await Should.ThrowAsync<PobException>(() => source.ReadAsync(PublicPaths.Program, Cancel))).Code.ShouldBe(ErrorCodes.PublicFileMissing);
    }

    [Theory]
    [InlineData("200 OK", "hello")]
    [InlineData("404 Not Found", null)]
    public async Task Web_source_reads_and_reports_missing_files(string status, string? expected)
    {
        using var host = new OneAnswerHost(status, "hello");
        var body = await PublicSource.OpenProgram(host.Url, "p", _client).TryReadAsync(PublicPaths.Statement(0), Cancel);
        (body is null ? null : Encoding.UTF8.GetString(body)).ShouldBe(expected);
        (await host.RequestLine).ShouldBe("GET /programs/p/statements/0.jws HTTP/1.1");
    }

    [Theory]
    [InlineData("500 Error")]
    [InlineData("302 Found")]
    public async Task Web_source_refuses_errors_and_redirects(string status)
    {
        using var host = new OneAnswerHost(status, "", "Location: http://127.0.0.1:1/\r\n");
        var source = PublicSource.OpenProgram(host.Url, "p", _client);
        (await Should.ThrowAsync<PobException>(() => source.TryReadAsync(PublicPaths.Program, Cancel))).Code.ShouldBe(ErrorCodes.PublicFileMissing);
    }

    [Fact]
    public async Task Unreachable_hosts_are_reported()
    {
        var source = PublicSource.OpenProgram("http://127.0.0.1:1", "p", _client);
        (await Should.ThrowAsync<PobException>(() => source.TryReadAsync(PublicPaths.Program, Cancel))).Code.ShouldBe(ErrorCodes.PublicFileMissing);
    }

    [Fact]
    public void Paths_follow_the_spec()
    {
        PublicPaths.Checkpoint(7).ShouldBe("checkpoints/7.jws");
        PublicPaths.Cosignature(7, "w1").ShouldBe("cosignatures/7/w1.jws");
        PublicPaths.LatestCheckpoint.ShouldBe("checkpoints/latest.jws");
    }

    [Fact]
    public void Report_builder_keeps_the_worst_result_in_catalog_order()
    {
        var builder = new ReportBuilder { ProgramId = "p", AsOf = Timestamp.Parse("2026-11-25T00:00:00Z") };
        builder.Add("chain.finality", CheckOutcome.PendingOnchain, "waiting");
        builder.Add("chain.finality", CheckOutcome.Pass, "ignored");
        builder.Require("statement.signature", true, "unused").ShouldBeTrue();
        builder.Require("statement.signature", false, "first").ShouldBeFalse();
        builder.Require("statement.signature", false, "second");
        builder.Add("reconcile.coverage", CheckOutcome.Pass, "dropped");
        var report = builder.Build(DateTimeOffset.UnixEpoch, "test/1");

        report.Checks.ShouldBe(
        [
            new CheckResult("statement.signature", CheckOutcome.Fail, "first"),
            new CheckResult("reconcile.coverage", CheckOutcome.Pass, ""),
            new CheckResult("chain.finality", CheckOutcome.PendingOnchain, "waiting"),
        ]);
        report.Status.ShouldBe(ReportStatus.Invalid);
        builder.Add("no.such", CheckOutcome.Pass);
        Should.Throw<PobException>(() => builder.Build(DateTimeOffset.UnixEpoch, "test/1")).Code.ShouldBe(ErrorCodes.FormatSchema);
    }

    private sealed class OneAnswerHost : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public OneAnswerHost(string status, string body, string headers = "")
        {
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";
            RequestLine = ServeAsync($"HTTP/1.1 {status}\r\n{headers}Content-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
        }

        public string Url { get; }

        public Task<string> RequestLine { get; }

        public void Dispose() => _listener.Dispose();

        private async Task<string> ServeAsync(string answer)
        {
            using var client = await _listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream);
            var first = await reader.ReadLineAsync() ?? "";
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync()))
            {
                // Skip the request headers.
            }
            await stream.WriteAsync(Encoding.ASCII.GetBytes(answer));
            return first;
        }
    }
}
