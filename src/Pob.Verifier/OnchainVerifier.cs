using System.Globalization;
using System.Text;
using Pob.Core;
using Pob.Core.Compact;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;
using Pob.Core.Onchain;
using Pob.Core.Reconciliation;
using Pob.Core.Reports;

namespace Pob.Verifier;

/// <summary>
/// Compares the published files of a program with the registry: program, every statement, gaps and finality (spec section 6).
/// </summary>
public sealed class OnchainVerifier(IPublicSource files, IRegistryReader reader)
{
    /// <summary>The bank's keys from its own address, or null for the published mirror.</summary>
    public Jwks? BankKeys { get; init; }

    /// <summary>Checks every accepted statement from <paramref name="fromSeq"/> on.</summary>
    public async Task<VerificationReport> VerifyAsync(string programId, long fromSeq, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var report = new ReportBuilder { ProgramId = programId };
        var published = await ProgramFiles.LoadAsync(files, BankKeys, cancellationToken).ConfigureAwait(false);
        if (published.Program.ProgramId != programId)
        {
            throw new PobException(ErrorCodes.ChainProgram, $"The public files are for {published.Program.ProgramId}, not {programId}.");
        }
        OnchainProgram program;
        try
        {
            program = await ProgramLocator.FindAsync(reader, programId, published.FintechKeys, published.BankKeys, cancellationToken).ConfigureAwait(false);
        }
        catch (PobException ex) when (ex.Code == ErrorCodes.ChainProgram)
        {
            report.Add("chain.program", CheckOutcome.Fail, ex.Message);
            return report.Build(now, ProtocolVersion.DotnetVerifier);
        }

        CheckProgram(report, published, program);
        Statement? latest = null;
        for (var seq = fromSeq; seq < program.Count; seq++)
        {
            latest = await CheckStatementAsync(report, published, program, seq, cancellationToken).ConfigureAwait(false);
        }
        report.Add("chain.sequence", CheckOutcome.Pass);
        if (latest is not null)
        {
            report.AsOf = latest.AsOf;
            report.StatementId = latest.StatementId();
            var gap = TimeRules.MissedBusinessDays(latest.AsOf.LocalDate, DateOnly.FromDateTime(now.ToOffset(latest.AsOf.Value.Offset).DateTime));
            report.Add("log.posting_gap", TimeRules.PostingGap(gap), Text($"{gap} business days passed without a statement."));
        }
        await CheckFinalityAsync(report, program, cancellationToken).ConfigureAwait(false);
        return report.Build(now, ProtocolVersion.DotnetVerifier);
    }

    /// <summary>
    /// Compares one statement with the registry. Returns false when it is not onchain, which is pending when
    /// <paramref name="mayBePending"/> is set and the registry has not reached its position yet.
    /// </summary>
    internal static async Task<bool> CheckOneAsync(
        ReportBuilder report,
        IRegistryReader reader,
        ProgramFiles published,
        Statement statement,
        bool mayBePending,
        CancellationToken cancellationToken)
    {
        OnchainProgram program;
        try
        {
            program = await ProgramLocator.FindAsync(reader, statement.ProgramId, published.FintechKeys, published.BankKeys, cancellationToken).ConfigureAwait(false);
        }
        catch (PobException ex) when (ex.Code == ErrorCodes.ChainProgram)
        {
            report.Add("chain.program", CheckOutcome.Fail, ex.Message);
            return false;
        }
        CheckProgram(report, published, program);
        var seq = statement.Log.Seq;
        if (await reader.FindStatementAsync(program.RegistryId, seq, finalized: false, cancellationToken).ConfigureAwait(false) is not { } onchain)
        {
            if (mayBePending && seq >= program.Count)
            {
                report.Add("chain.finality", CheckOutcome.PendingOnchain, Text($"Statement {seq} is published but not posted yet."));
            }
            else
            {
                report.Add("chain.statement_match", CheckOutcome.Fail, Text($"Statement {seq} is not onchain."));
            }
            return false;
        }
        report.Require("chain.statement_match", Matches(statement, onchain, seq), Text($"Statement {seq} differs from the published one."));
        var final = await reader.FindStatementAsync(program.RegistryId, seq, finalized: true, cancellationToken).ConfigureAwait(false);
        report.Add("chain.finality", final is null ? CheckOutcome.PendingOnchain : CheckOutcome.Pass, Text($"Statement {seq} is not final yet."));
        return true;
    }

    private static void CheckProgram(ReportBuilder report, ProgramFiles published, OnchainProgram program)
    {
        const string id = "chain.program";
        var expected = published.Program;
        report.Require(id, program.ProgramKey == Hex.Encode(CompactKeys.ForProgram(expected.ProgramId)), "The registered program key differs.");
        report.Require(id, published.BankKeys.Find(program.BankKeyThumbprint) is not null, "The bank's onchain key is not in its published JWKS.");
        report.Require(id, program.Policy == expected.Policy, "The registered policy differs from the published one.");
        report.Require(
            id,
            program.FboKeys.SequenceEqual(ChainMessages.SortedFboKeys(expected.FboAccounts).Select(k => Hex.Encode(k)), StringComparer.Ordinal),
            "The registered FBO accounts differ from the published ones.");
    }

    private async Task<Statement?> CheckStatementAsync(ReportBuilder report, ProgramFiles published, OnchainProgram program, long seq, CancellationToken cancellationToken)
    {
        const string match = "chain.statement_match";
        var onchain = await reader.FindStatementAsync(program.RegistryId, seq, finalized: false, cancellationToken).ConfigureAwait(false);
        if (onchain is null)
        {
            report.Add("chain.sequence", CheckOutcome.Fail, Text($"Statement {seq} is missing onchain."));
            return null;
        }
        if (await files.TryReadAsync(PublicPaths.Statement(seq), cancellationToken).ConfigureAwait(false) is not { } file)
        {
            report.Add("chain.sequence", CheckOutcome.Fail, Text($"Statement {seq} is onchain but not published."));
            return null;
        }

        var jws = PobJws.Verify(Encoding.ASCII.GetString(file), JwsTypes.Statement, published.FintechKeys);
        if (!report.Require("statement.signature", jws.IsValid, Text($"Statement {seq}: {jws.Detail}")))
        {
            return null;
        }
        Statement statement;
        try
        {
            statement = Statement.Parse(jws.Payload);
            _ = statement.ToCompact();
        }
        catch (PobException ex)
        {
            report.Add("statement.format", CheckOutcome.Fail, Text($"Statement {seq}: {ex.Message}"));
            return null;
        }
        report.Require(match, Matches(statement, onchain, seq), Text($"Statement {seq} differs from the published one."));
        if (seq == program.Count - 1)
        {
            AddStatus(report, onchain);
        }
        return statement;
    }

    private static bool Matches(Statement statement, OnchainStatement onchain, long seq) =>
        statement.Log.Seq == seq
        && onchain.Digest == Hex.Encode(statement.ToCompact().Digest())
        && onchain.RootHash == Hex.Encode(statement.Tree.RootHash.Span)
        && onchain.RootSum == statement.Tree.RootSum
        && onchain.TreeSize == statement.Tree.TreeSize
        && onchain.AsOfUnix == statement.AsOf.UnixSeconds
        && onchain.CoverageBps == statement.Reconciliation.CoverageBps
        && onchain.Status == statement.Reconciliation.Status;

    private static void AddStatus(ReportBuilder report, OnchainStatement onchain)
    {
        var detail = Text($"Onchain coverage is {onchain.CoverageBps} basis points.");
        var covered = onchain.CoverageBps >= Reconciler.FullBps;
        report.Add(
            "reconcile.coverage",
            onchain.Status == StatementStatus.Fail ? CheckOutcome.Fail : covered ? CheckOutcome.Pass : CheckOutcome.Warn,
            detail);
        report.Add(
            "reconcile.limit",
            onchain.Status == StatementStatus.Warn && covered ? CheckOutcome.Warn : CheckOutcome.Pass,
            "Reconciling items are above the policy limit.");
    }

    private async Task CheckFinalityAsync(ReportBuilder report, OnchainProgram program, CancellationToken cancellationToken)
    {
        const string id = "chain.finality";
        if (await files.TryReadAsync(PublicPaths.Statement(program.Count), cancellationToken).ConfigureAwait(false) is not null)
        {
            report.Add(id, CheckOutcome.PendingOnchain, Text($"Statement {program.Count} is published but not posted yet."));
        }
        if (program.Count > 0)
        {
            var final = await reader.FindStatementAsync(program.RegistryId, program.Count - 1, finalized: true, cancellationToken).ConfigureAwait(false);
            report.Add(id, final is null ? CheckOutcome.PendingOnchain : CheckOutcome.Pass, Text($"Statement {program.Count - 1} is not final yet."));
        }
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
