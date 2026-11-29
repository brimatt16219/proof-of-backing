using System.Security.Cryptography;
using Pob.Core;
using Pob.Core.Escrow;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Onchain;
using Pob.Core.Reports;
using Pob.Core.Tree;

namespace Pob.Verifier;

/// <summary>The result of opening an escrow bundle. The ledger is private.</summary>
/// <param name="Report">The report. It holds no customer data.</param>
/// <param name="Ledger">The recovered ledger, or null unless every check passed.</param>
public sealed record EscrowRecovery(VerificationReport Report, IReadOnlyList<LedgerEntry>? Ledger);

/// <summary>The result of an audit.</summary>
/// <param name="Report">The report. It holds no customer data.</param>
/// <param name="Statement">The audited statement, or null when it was not found.</param>
/// <param name="Customers">The number of escrowed customers, or null when the bundle could not be read.</param>
public sealed record AuditResult(VerificationReport Report, Statement? Statement, int? Customers);

/// <summary>
/// Decrypts an escrow bundle and proves that it holds the ledger behind a published statement (spec section 7).
/// </summary>
/// <param name="files">The public files of the bundle's program.</param>
/// <param name="format">The plaintext format.</param>
/// <param name="reader">The registry to compare with as well, or null.</param>
public sealed class EscrowVerifier(IPublicSource files, IEscrowFormat format, IRegistryReader? reader = null)
{
    /// <summary>The bank's keys from its own address, or null for the published mirror.</summary>
    public Jwks? BankKeys { get; init; }

    /// <summary>Runs the recovery check.</summary>
    /// <param name="bundle">The bundle.</param>
    /// <param name="recipientKey">The escrow agent's private key.</param>
    /// <param name="now">The time of the check.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="PobException">When the program description or keys cannot be read.</exception>
    public async Task<EscrowRecovery> OpenAsync(EscrowBundle bundle, ECDiffieHellman recipientKey, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var (report, _, ledger) = await RunAsync(bundle, recipientKey, now, null, cancellationToken).ConfigureAwait(false);
        return new EscrowRecovery(report, report.Status == ReportStatus.Pass ? ledger : null);
    }

    /// <summary>
    /// Auditor mode: the recovery check, and the full check of the statement with its attestations, math and status.
    /// Staleness is not checked, because audits look at past days.
    /// </summary>
    /// <param name="bundle">The bundle.</param>
    /// <param name="recipientKey">The escrow agent's private key.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="PobException">When the program description or keys cannot be read.</exception>
    public async Task<AuditResult> AuditAsync(EscrowBundle bundle, ECDiffieHellman recipientKey, VerifySettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var (report, statement, ledger) = await RunAsync(bundle, recipientKey, settings.Now, settings, cancellationToken).ConfigureAwait(false);
        return new AuditResult(report, statement, ledger?.Length);
    }

    private async Task<(VerificationReport Report, Statement? Statement, LedgerEntry[]? Ledger)> RunAsync(
        EscrowBundle bundle,
        ECDiffieHellman recipientKey,
        DateTimeOffset now,
        VerifySettings? audit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(recipientKey);
        var header = bundle.Header;
        var report = new ReportBuilder { ProgramId = header.ProgramId, AsOf = header.AsOf };
        Statement? statement = null;
        LedgerEntry[]? ledger = null;
        try
        {
            var keys = ProgramFiles.ParseKeys(await files.ReadAsync(PublicPaths.FintechJwks, cancellationToken).ConfigureAwait(false));
            var day = await LogChecks.FindAsync(files, header.ProgramId, keys, e => e.AsOf.Text == header.AsOf.Text, header.AsOf, cancellationToken).ConfigureAwait(false)
                ?? throw new PobException("escrow.bundle_hash", $"No published statement has the cutoff {header.AsOf.Text}.");
            statement = day.Statement;
            report.StatementId = statement.StatementId();
            LogChecks.AddDayPasses(report);
            StatementVerifier.CheckCompact(report, statement, day.Kid, keys);
            if (audit is not null)
            {
                var program = await ProgramFiles.LoadAsync(files, BankKeys, cancellationToken).ConfigureAwait(false);
                StatementVerifier.CheckContent(report, statement, program);
                StatementVerifier.CheckStatus(report, statement, audit.LocalPolicy);
                StatementVerifier.CheckTimeliness(report, statement);
            }
            CheckBundle(report, bundle, statement);
            if (reader is not null)
            {
                var program = await ProgramFiles.LoadAsync(files, BankKeys, cancellationToken).ConfigureAwait(false);
                await OnchainVerifier.CheckOneAsync(report, reader, program, statement, mayBePending: false, cancellationToken).ConfigureAwait(false);
            }
            ledger = Recover(report, bundle, recipientKey, statement);
        }
        catch (PobException ex) when (CheckCatalog.Find(ex.Code) is not null)
        {
            report.Add(ex.Code, CheckOutcome.Fail, ex.Message);
        }
        return (report.Build(now, ProtocolVersion.DotnetVerifier), statement, ledger);
    }

    private static void CheckBundle(ReportBuilder report, EscrowBundle bundle, Statement statement)
    {
        const string hash = "escrow.bundle_hash";
        report.Require(hash, bundle.BundleHash() == statement.Escrow.BundleHash, "The bundle is not the one named in the statement.");
        report.Require(hash, bundle.Header.RecipientKid == statement.Escrow.RecipientKid, "The statement names another recipient key.");
        report.Require(hash, bundle.Header.StatementDigest == Hex.Encode(statement.Compact.Digest.Span), "The bundle names another statement digest.");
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
}
