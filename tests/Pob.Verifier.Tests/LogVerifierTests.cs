using System.Text;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;
using Pob.Core.Reports;
using Pob.Publisher;
using Pob.Publisher.Tests;

namespace Pob.Verifier.Tests;

public sealed class LogVerifierTests : IDisposable
{
    private readonly PublisherFixture _f = new();

    public LogVerifierTests() => PublishDays(0, 3);

    public void Dispose() => _f.Dispose();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static Timestamp Day(int day) => Timestamp.From(PublisherFixture.DayOne.Value.AddDays(day));

    private void PublishDays(int from, int count)
    {
        for (var day = from; day < from + count; day++)
        {
            _f.Clock.SetUtcNow(Day(day).Value.AddHours(2));
            _f.Publish(Day(day));
        }
    }

    private Task<VerificationReport> VerifyAsync(long from = 0, string program = PublisherFixture.ProgramId, DateTimeOffset? now = null) =>
        new LogVerifier(new FolderPublicSource(_f.ProgramFolder)).VerifyAsync(program, from, 0, null, now ?? Day(2).Value.AddHours(5), Cancel);

    private string FileAt(string relative) => Path.Combine(_f.ProgramFolder, relative);

    private async Task FailsAsync(string check)
    {
        var report = await VerifyAsync();
        report.Status.ShouldBe(ReportStatus.Invalid);
        report.Checks.Single(c => c.Outcome == CheckOutcome.Fail).Id.ShouldBe(check);
        VerificationReport.Parse(report.ToCanonicalJson()).Status.ShouldBe(ReportStatus.Invalid);
    }

    private LogEntry Entry(long seq) => LogEntry.Parse(File.ReadAllBytes(FileAt(PublicPaths.Entry(seq))));

    private void Save(LogEntry entry, long at) => File.WriteAllBytes(FileAt(PublicPaths.Entry(at)), entry.ToCanonicalJson());

    private void SaveCheckpoint(string relative, Checkpoint checkpoint)
    {
        using var program = LoadedProgram.Load(_f.ConfigPath, new PemFileKeyStore());
        File.WriteAllText(FileAt(relative), PobJws.Sign(JwsTypes.Checkpoint, checkpoint.ToCanonicalJson(), program.Signer));
    }

    private void SaveStatement(long seq, Func<Statement, Statement> change, bool updateEntry)
    {
        using var program = LoadedProgram.Load(_f.ConfigPath, new PemFileKeyStore());
        var statement = change(Statement.Parse(JwsCompact.Parse(File.ReadAllText(FileAt(PublicPaths.Statement(seq)))).PayloadBytes));
        File.WriteAllText(FileAt(PublicPaths.Statement(seq)), PobJws.Sign(JwsTypes.Statement, statement.ToCanonicalJson(), program.Signer));
        if (updateEntry)
        {
            Save(Entry(seq) with { StatementId = statement.StatementId() }, seq);
        }
    }

    [Fact]
    public async Task A_good_log_passes()
    {
        var report = await VerifyAsync();
        report.Status.ShouldBe(ReportStatus.Pass);
        report.AsOf!.Text.ShouldBe(Day(2).Text);
        report.Checks.Select(c => c.Id).ShouldBe(
        [
            "statement.format", "statement.signature", "statement.program", "log.format", "log.chain", "log.statement", "log.checkpoint",
            "log.business_days", "log.posting_gap",
        ]);
        (await VerifyAsync(2)).Status.ShouldBe(ReportStatus.Pass);
    }

    [Fact]
    public async Task Starting_after_the_end_fails()
    {
        (await VerifyAsync(3)).Checks.Single(c => c.Id == "log.chain").Detail.ShouldContain("ends at 2");
    }

    [Fact]
    public async Task Another_program_fails()
    {
        (await VerifyAsync(program: "other")).Checks.Single().Id.ShouldBe("statement.program");
    }

    [Fact]
    public async Task Missing_malformed_or_misplaced_entries_fail()
    {
        var good = await File.ReadAllBytesAsync(FileAt(PublicPaths.Entry(1)), Cancel);
        File.Delete(FileAt(PublicPaths.Entry(1)));
        await FailsAsync("log.format");
        await File.WriteAllTextAsync(FileAt(PublicPaths.Entry(1)), "{}", Cancel);
        await FailsAsync("log.format");
        await File.WriteAllBytesAsync(FileAt(PublicPaths.Entry(1)), (Entry(0) with { Seq = 2 }).ToCanonicalJson(), Cancel);
        await FailsAsync("log.format");
        Save(LogEntry.Parse(good) with { ProgramId = "other" }, 1);
        await FailsAsync("log.format");
    }

    [Fact]
    public async Task Broken_links_and_cutoffs_fail()
    {
        var first = Entry(0);
        var second = Entry(1);
        Save(second with { PrevEntryHash = new string('1', 64) }, 1);
        await FailsAsync("log.chain");
        Save(second with { AsOf = Day(0) }, 1);
        await FailsAsync("log.chain");
        Save(second, 1);
        Save(first with { PrevEntryHash = new string('1', 64) }, 0);
        await FailsAsync("log.chain");
    }

    [Fact]
    public async Task Missing_or_swapped_statements_fail()
    {
        var path = FileAt(PublicPaths.Statement(1));
        var good = await File.ReadAllTextAsync(path, Cancel);
        File.Copy(FileAt(PublicPaths.Statement(2)), path, overwrite: true);
        await FailsAsync("log.statement");
        File.Delete(path);
        await FailsAsync("log.statement");
        await File.WriteAllTextAsync(path, good[..^6] + "AAAAAA", Cancel);
        await FailsAsync("statement.signature");
        using (var program = LoadedProgram.Load(_f.ConfigPath, new PemFileKeyStore()))
        {
            await File.WriteAllTextAsync(path, PobJws.Sign(JwsTypes.Statement, "{}"u8.ToArray(), program.Signer), Cancel);
            await FailsAsync("statement.format");
            var header = Encoding.UTF8.GetBytes($"{{\"alg\":\"ES256\",\"kid\":\"{program.Signer.PublicKey.Kid}\",\"typ\":\"{JwsTypes.Statement}\"}}");
            var input = $"{Core.Base64UrlStrict.Encode(header)}.{Core.Base64UrlStrict.Encode("{ }"u8)}";
            await File.WriteAllTextAsync(path, $"{input}.{Core.Base64UrlStrict.Encode(program.Signer.Sign(Encoding.ASCII.GetBytes(input)))}", Cancel);
            await FailsAsync("statement.format");
        }
    }

    [Fact]
    public async Task Wrong_previous_statement_digests_fail()
    {
        SaveStatement(1, s => s with { Log = s.Log with { PrevStatementDigest = new string('1', 64) } }, updateEntry: true);
        await FailsAsync("log.statement");
    }

    [Fact]
    public async Task First_statement_must_start_the_chain()
    {
        SaveStatement(0, s => s with { Log = s.Log with { PrevStatementDigest = new string('1', 64) } }, updateEntry: true);
        await FailsAsync("log.statement");
    }

    [Fact]
    public async Task Statement_must_agree_with_its_entry()
    {
        SaveStatement(1, s => s with { Log = s.Log with { PrevEntryHash = new string('1', 64) } }, updateEntry: true);
        await FailsAsync("log.statement");
    }

    [Fact]
    public async Task Missing_wrong_or_foreign_checkpoints_fail()
    {
        var path = FileAt(PublicPaths.Checkpoint(1));
        SaveCheckpoint(PublicPaths.Checkpoint(1), new Checkpoint(PublisherFixture.ProgramId, 1, new string('1', 64), Day(1)));
        await FailsAsync("log.checkpoint");
        SaveCheckpoint(PublicPaths.Checkpoint(1), new Checkpoint("other", 1, Entry(1).EntryHash(), Day(1)));
        await FailsAsync("log.checkpoint");
        await File.WriteAllTextAsync(path, "garbage", Cancel);
        await FailsAsync("log.checkpoint");
        File.Delete(path);
        await FailsAsync("log.checkpoint");
    }

    [Fact]
    public async Task Newest_checkpoint_must_match_the_log()
    {
        SaveCheckpoint(PublicPaths.LatestCheckpoint, new Checkpoint(PublisherFixture.ProgramId, 2, new string('1', 64), Day(2)));
        await FailsAsync("log.checkpoint");
    }

    [Fact]
    public async Task Skipped_business_days_warn()
    {
        // DayOne is a Monday, so day 2 is Wednesday and day 4 is Friday.
        PublishDays(4, 1);
        var report = await VerifyAsync(now: Day(4).Value.AddHours(5));
        report.Status.ShouldBe(ReportStatus.Warn);
        report.Checks.Single(c => c.Id == "log.business_days").Detail.ShouldContain("1 business days");
    }

    [Fact]
    public async Task Weekends_are_not_skipped_days()
    {
        PublishDays(3, 2);
        PublishDays(7, 1);
        (await VerifyAsync(now: Day(7).Value.AddHours(5))).Status.ShouldBe(ReportStatus.Pass);
    }

    [Fact]
    public async Task A_program_that_stops_publishing_fails_after_three_business_days()
    {
        (await VerifyAsync(now: Day(4).Value.AddHours(5))).Status.ShouldBe(ReportStatus.Warn);
        (await VerifyAsync(now: Day(8).Value.AddHours(5))).Status.ShouldBe(ReportStatus.Fail);
    }
}
