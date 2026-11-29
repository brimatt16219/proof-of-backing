using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Pob.Core;
using Pob.Core.Escrow;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Log;
using Pob.Core.Onchain;
using Pob.Core.Reports;
using Pob.Core.Tree;

namespace Pob.Verifier;

/// <summary>The result of opening an escrow bundle. The ledger is private.</summary>
/// <param name="Report">The report. It holds no customer data.</param>
/// <param name="Ledger">The recovered ledger, or null unless every check passed.</param>
public sealed record EscrowRecovery(VerificationReport Report, IReadOnlyList<LedgerEntry>? Ledger);

/// <summary>
/// Decrypts an escrow bundle and proves that it holds the ledger behind a published statement (spec section 7).
/// </summary>
/// <param name="files">The public files of the bundle's program.</param>
/// <param name="format">The plaintext format.</param>
/// <param name="reader">The registry to compare with as well, or null.</param>
public sealed class EscrowVerifier(IPublicSource files, IEscrowFormat format, IRegistryReader? reader = null)
{
    private static readonly string[] CheckedByTheLog =
        ["statement.format", "statement.signature", "log.format", "log.chain", "log.statement", "log.checkpoint"];

    /// <summary>Runs the recovery check.</summary>
    /// <param name="bundle">The bundle.</param>
    /// <param name="recipientKey">The escrow agent's private key.</param>
    /// <param name="now">The time of the check.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public async Task<EscrowRecovery> OpenAsync(EscrowBundle bundle, ECDiffieHellman recipientKey, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(recipientKey);
        var header = bundle.Header;
        var report = new ReportBuilder { ProgramId = header.ProgramId, AsOf = header.AsOf };
        LedgerEntry[]? ledger = null;
        try
        {
            var keys = await ReadKeysAsync(PublicPaths.FintechJwks, cancellationToken).ConfigureAwait(false);
            var day = await FindDayAsync(header, keys, cancellationToken).ConfigureAwait(false);
            report.StatementId = day.Statement.StatementId();
            CheckStatement(report, bundle, day, keys);
            if (reader is not null)
            {
                await CheckOnchainAsync(report, reader, day.Statement, keys, cancellationToken).ConfigureAwait(false);
            }
            ledger = Recover(report, bundle, recipientKey, day.Statement);
        }
        catch (PobException ex) when (CheckCatalog.Find(ex.Code) is not null)
        {
            report.Add(ex.Code, CheckOutcome.Fail, ex.Message);
        }
        var result = report.Build(now, ProtocolVersion.DotnetVerifier);
        return new EscrowRecovery(result, result.Status == ReportStatus.Pass ? ledger : null);
    }

    /// <summary>Finds the day by its cutoff, from the newest entry back, because a bundle has no sequence number.</summary>
    private async Task<LogDay> FindDayAsync(EscrowHeader header, Jwks keys, CancellationToken cancellationToken)
    {
        var latest = SignedCheckpoint.Open(
            Encoding.ASCII.GetString(await files.ReadAsync(PublicPaths.LatestCheckpoint, cancellationToken).ConfigureAwait(false)),
            header.ProgramId,
            keys).Payload;
        var walker = new LogWalker(files, header.ProgramId, keys);
        for (var seq = latest.Seq; seq >= 0; seq--)
        {
            var entry = await walker.ReadEntryAsync(seq, cancellationToken).ConfigureAwait(false);
            if (entry.AsOf.Text == header.AsOf.Text)
            {
                return await walker.ReadDayAsync(seq, null, cancellationToken).ConfigureAwait(false);
            }
            if (entry.AsOf.Value < header.AsOf.Value)
            {
                break;
            }
        }
        throw new PobException("escrow.bundle_hash", $"No published statement has the cutoff {header.AsOf.Text}.");
    }

    private static void CheckStatement(ReportBuilder report, EscrowBundle bundle, LogDay day, Jwks keys)
    {
        var statement = day.Statement;
        foreach (var id in CheckedByTheLog)
        {
            report.Add(id, CheckOutcome.Pass);
        }
        var code = statement.Compact.Check(statement.ToCompact().Preimage(), keys.Find(day.Kid)!);
        report.Require("statement.compact", code is null, $"The compact signature failed with {code}.");

        const string hash = "escrow.bundle_hash";
        report.Require(hash, bundle.BundleHash() == statement.Escrow.BundleHash, "The bundle is not the one named in the statement.");
        report.Require(hash, bundle.Header.RecipientKid == statement.Escrow.RecipientKid, "The statement names another recipient key.");
        report.Require(hash, bundle.Header.StatementDigest == Hex.Encode(statement.Compact.Digest.Span), "The bundle names another statement digest.");
    }

    private async Task CheckOnchainAsync(ReportBuilder report, IRegistryReader registry, Statement statement, Jwks fintechKeys, CancellationToken cancellationToken)
    {
        var bankKeys = await ReadKeysAsync(PublicPaths.BankJwks, cancellationToken).ConfigureAwait(false);
        OnchainProgram program;
        try
        {
            program = await ProgramLocator.FindAsync(registry, statement.ProgramId, fintechKeys, bankKeys, cancellationToken).ConfigureAwait(false);
        }
        catch (PobException ex) when (ex.Code == ErrorCodes.ChainProgram)
        {
            report.Add("chain.program", CheckOutcome.Fail, ex.Message);
            return;
        }
        var seq = statement.Log.Seq;
        if (await registry.FindStatementAsync(program.RegistryId, seq, finalized: false, cancellationToken).ConfigureAwait(false) is not { } onchain)
        {
            report.Add("chain.statement_match", CheckOutcome.Fail, Text($"Statement {seq} is not onchain."));
            return;
        }
        report.Require("chain.statement_match", OnchainVerifier.Matches(statement, onchain, seq), Text($"Statement {seq} differs from the published one."));
        var final = await registry.FindStatementAsync(program.RegistryId, seq, finalized: true, cancellationToken).ConfigureAwait(false);
        report.Add("chain.finality", final is null ? CheckOutcome.PendingOnchain : CheckOutcome.Pass, Text($"Statement {seq} is not final yet."));
    }

    private LedgerEntry[]? Recover(ReportBuilder report, EscrowBundle bundle, ECDiffieHellman key, Statement statement)
    {
        if (Decrypt(report, bundle, key) is not { } contents)
        {
            return null;
        }
        var manifest = contents.Manifest;
        var header = bundle.Header;
        report.Require(
            "escrow.decrypt",
            manifest.ProgramId == header.ProgramId && manifest.AsOf.Text == header.AsOf.Text && manifest.StatementDigest == header.StatementDigest,
            "The manifest is for another program, cutoff or statement.");

        const string unique = "escrow.accounts_unique";
        var seen = new HashSet<string>(contents.Records.Count, StringComparer.Ordinal);
        if (!report.Require(unique, contents.Records.All(r => seen.Add(r.CustomerRef)), "A customer appears more than once."))
        {
            return null;
        }
        report.Require(
            unique,
            contents.Records.All(r => r.Account == Hex.Encode(TreeHash.Account(statement.ProgramId, r.CustomerRef))),
            "An account commitment does not belong to its customer.");

        LedgerEntry[] ledger = [.. contents.Records.Select(r => new LedgerEntry(r.CustomerRef, r.Balance))];
        MerkleSumTree tree;
        try
        {
            tree = MerkleSumTree.Build(new TreeContext(statement.ProgramId, statement.AsOf.Text), manifest.DailySecret.Span, ledger, statement.Tree.TreeSize);
        }
        catch (PobException ex) when (ex.Code == ErrorCodes.AmountOverflow)
        {
            report.Add("escrow.totals", CheckOutcome.Fail, "The escrowed balances add up to more than an amount can hold.");
            return null;
        }
        CheckTree(report, tree, manifest, statement);
        return ledger;
    }

    private static void CheckTree(ReportBuilder report, MerkleSumTree tree, EscrowManifest manifest, Statement statement)
    {
        var rebuilt = tree.Commitment;
        var published = statement.Tree;
        const string totals = "escrow.totals";
        report.Require(totals, rebuilt.RootSum == manifest.Liabilities && tree.Receivables == manifest.Receivables, "The records and the manifest disagree.");
        report.Require(totals, rebuilt.RootSum == published.RootSum && tree.Receivables == statement.Reconciliation.Receivables, "The records and the statement disagree.");
        report.Require(
            "escrow.root_match",
            rebuilt.TreeSize == published.TreeSize && rebuilt.RootSum == published.RootSum && rebuilt.RootHash.Span.SequenceEqual(published.RootHash.Span),
            "The tree rebuilt from escrow has another root than the statement.");
    }

    private EscrowContents? Decrypt(ReportBuilder report, EscrowBundle bundle, ECDiffieHellman key)
    {
        byte[]? plaintext = null;
        try
        {
            plaintext = EscrowCipher.Open(bundle, key);
            return format.Read(plaintext);
        }
        catch (PobException ex) when (ex.Code == ErrorCodes.EscrowDecrypt)
        {
            report.Add("escrow.decrypt", CheckOutcome.Fail, ex.Message);
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private async Task<Jwks> ReadKeysAsync(string path, CancellationToken cancellationToken) =>
        Jwks.Parse(Encoding.UTF8.GetString(await files.ReadAsync(path, cancellationToken).ConfigureAwait(false)));

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
