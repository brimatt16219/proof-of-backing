using System.Globalization;
using System.Text;
using Pob.Core;
using Pob.Core.Attestations;
using Pob.Core.Compact;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;
using Pob.Core.Reconciliation;
using Pob.Core.Reports;

namespace Pob.Verifier;

/// <summary>The public description and keys a statement is checked against.</summary>
/// <param name="Program">The program description.</param>
/// <param name="FintechKeys">The fintech's keys.</param>
/// <param name="BankKeys">The bank's keys. The bank's own address is authoritative; the published copy is a mirror.</param>
public sealed record ProgramFiles(ProgramPublic Program, Jwks FintechKeys, Jwks BankKeys)
{
    /// <summary>Reads the published files.</summary>
    /// <param name="files">The public files of one program.</param>
    /// <param name="bankKeys">The bank's keys from its own address, or null for the published mirror.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="PobException">When a file is missing or malformed.</exception>
    public static async Task<ProgramFiles> LoadAsync(IPublicSource files, Jwks? bankKeys, CancellationToken cancellationToken) => new(
        ProgramPublic.Parse(await files.ReadAsync(PublicPaths.Program, cancellationToken).ConfigureAwait(false)),
        ParseKeys(await files.ReadAsync(PublicPaths.FintechJwks, cancellationToken).ConfigureAwait(false)),
        bankKeys ?? ParseKeys(await files.ReadAsync(PublicPaths.BankJwks, cancellationToken).ConfigureAwait(false)));

    /// <summary>Parses a JWKS file.</summary>
    public static Jwks ParseKeys(byte[] utf8) => Jwks.Parse(Encoding.UTF8.GetString(utf8));
}

/// <summary>How to verify.</summary>
/// <param name="Now">The time of the check.</param>
/// <param name="LocalPolicy">The verifier's own policy, or null. The stricter value of each rule applies.</param>
public sealed record VerifySettings(DateTimeOffset Now, Policy? LocalPolicy = null);

/// <summary>
/// Verifies one signed statement from files alone: signatures, program, attestations, math, status and time rules (spec sections 4 and 5).
/// </summary>
public static class StatementVerifier
{
    /// <summary>Verifies a statement.</summary>
    /// <param name="statementJws">The signed statement.</param>
    /// <param name="files">The program description and keys.</param>
    /// <param name="settings">The settings.</param>
    public static VerificationReport Verify(string statementJws, ProgramFiles files, VerifySettings settings)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(settings);
        var report = new ReportBuilder();
        CheckAll(report, statementJws, files, settings);
        return report.Build(settings.Now, ProtocolVersion.DotnetVerifier);
    }

    /// <summary>Runs every check of a statement. Returns null when it cannot be opened.</summary>
    internal static Statement? CheckAll(ReportBuilder report, string statementJws, ProgramFiles files, VerifySettings settings)
    {
        var (statement, kid) = Open(report, statementJws, files.FintechKeys);
        if (statement is null)
        {
            return null;
        }
        CheckCompact(report, statement, kid, files.FintechKeys);
        CheckContent(report, statement, files);
        CheckStatus(report, statement, settings.LocalPolicy);
        CheckTimeliness(report, statement);
        CheckStaleness(report, statement, settings.Now);
        return statement;
    }

    /// <summary>Verifies the JWS and parses the payload.</summary>
    private static (Statement? Statement, string Kid) Open(ReportBuilder report, string statementJws, Jwks fintechKeys)
    {
        var jws = PobJws.Verify(statementJws, JwsTypes.Statement, fintechKeys);
        if (!jws.IsValid)
        {
            report.Add(jws.FailureCode == ErrorCodes.FormatCanonical ? "statement.format" : "statement.signature", CheckOutcome.Fail, jws.Detail);
            return (null, string.Empty);
        }
        report.Add("statement.signature", CheckOutcome.Pass);
        try
        {
            var statement = Statement.Parse(jws.Payload);
            _ = statement.ToCompact();
            report.Add("statement.format", CheckOutcome.Pass);
            report.ProgramId = statement.ProgramId;
            report.AsOf = statement.AsOf;
            report.StatementId = Statement.IdOf(jws.Payload);
            return (statement, jws.Kid!);
        }
        catch (PobException ex)
        {
            report.Add("statement.format", CheckOutcome.Fail, ex.Message);
            return (null, string.Empty);
        }
    }

    /// <summary>Checks the compact signature with the key that signed the JWS.</summary>
    internal static void CheckCompact(ReportBuilder report, Statement statement, string kid, Jwks fintechKeys)
    {
        var code = statement.Compact.Check(statement.ToCompact().Preimage(), fintechKeys.Find(kid)!);
        report.Require("statement.compact", code is null, Text(statement, $"The compact signature failed with {code}."));
    }

    /// <summary>Checks the program, attestations and math. Sets the uncapped coverage when the math holds.</summary>
    /// <returns>The bank's name, or null when an attestation could not be verified.</returns>
    internal static string? CheckContent(ReportBuilder report, Statement statement, ProgramFiles files)
    {
        var program = files.Program;
        report.Require(
            "statement.program",
            statement.ProgramId == program.ProgramId && statement.FintechId == program.FintechId && statement.FintechName == program.FintechName
                && statement.Currency == program.Currency && statement.Reconciliation.Policy == program.Policy,
            Text(statement, $"The statement differs from the program description."));
        report.CoverageBpsUncapped = null;
        if (CheckAttestations(report, statement, files) is not { } attestations)
        {
            return null;
        }
        CheckMath(report, statement, attestations);
        return attestations[0].BankName;
    }

    /// <summary>The amount rules under the statement's policy and, if given, under the stricter of it and the local one.</summary>
    internal static void CheckStatus(ReportBuilder report, Statement statement, Policy? localPolicy)
    {
        if (report.CoverageBpsUncapped is not { } coverage)
        {
            return;
        }
        var section = statement.Reconciliation;
        var policy = section.Policy;
        report.Add(
            "reconcile.coverage",
            coverage < policy.WarnFloorBps ? CheckOutcome.Fail : coverage < Reconciler.FullBps ? CheckOutcome.Warn : CheckOutcome.Pass,
            Invariant($"Coverage is {coverage} basis points. The shortfall is {Reconciler.Shortfall(section)}."));
        report.Add(
            "reconcile.limit",
            section.ReconcilingBps > policy.MaxReconcilingBps ? CheckOutcome.Warn : CheckOutcome.Pass,
            Invariant($"Reconciling items are {section.ReconcilingBps} basis points of liabilities. The limit is {policy.MaxReconcilingBps}."));
        if (localPolicy is null)
        {
            return;
        }
        var strict = new Policy(Math.Max(policy.WarnFloorBps, localPolicy.WarnFloorBps), Math.Min(policy.MaxReconcilingBps, localPolicy.MaxReconcilingBps));
        var status = Reconciler.Status(coverage, section.ReconcilingBps, strict);
        report.Add(
            "policy.local",
            status switch
            {
                StatementStatus.Pass => CheckOutcome.Pass,
                StatementStatus.Warn => CheckOutcome.Warn,
                _ => CheckOutcome.Fail,
            },
            Invariant($"The status is {status.ToString().ToUpperInvariant()} with a floor of {strict.WarnFloorBps} and an item limit of {strict.MaxReconcilingBps} basis points."));
    }

    /// <summary>Whether the statement was published in time.</summary>
    internal static void CheckTimeliness(ReportBuilder report, Statement statement) => report.Add(
        "statement.timeliness",
        TimeRules.IsPublishedLate(statement.AsOf, statement.PublishedAt) ? CheckOutcome.Warn : CheckOutcome.Pass,
        "The statement was published more than 36 hours after its cutoff.");

    /// <summary>Whether the statement is too old to rely on, or from the future.</summary>
    internal static void CheckStaleness(ReportBuilder report, Statement statement, DateTimeOffset now)
    {
        var early = statement.AsOf.Value > now;
        report.Add(
            "statement.staleness",
            early || TimeRules.IsStale(statement.AsOf, now) ? CheckOutcome.Warn : CheckOutcome.Pass,
            early ? "The cutoff is in the future." : "The cutoff is more than 72 hours ago.");
    }

    private static List<BankAttestation>? CheckAttestations(ReportBuilder report, Statement statement, ProgramFiles files)
    {
        var opened = new List<BankAttestation>();
        foreach (var jws in statement.Attestations)
        {
            var (attestation, failure) = AttestationVerifier.Open(jws, files.BankKeys);
            if (attestation is null)
            {
                report.Add(failure!.CheckId, CheckOutcome.Fail, Text(statement, $"{failure.Detail}"));
                return null;
            }
            opened.Add(attestation);
        }
        AddPasses(report, "attestation.format", "attestation.signature", "attestation.compact");

        var program = files.Program;
        var expected = new AttestationExpectation(program.ProgramId, program.BankId, statement.Currency, statement.AsOf, program.FboAccounts);
        if (AttestationVerifier.CheckSet(opened, expected) is { } setFailure)
        {
            report.Add(setFailure.CheckId, CheckOutcome.Fail, Text(statement, $"{setFailure.Detail}"));
        }
        else
        {
            AddPasses(report, "attestation.binding", "attestation.freshness", "attestation.accounts");
        }
        return opened;
    }

    private static void CheckMath(ReportBuilder report, Statement statement, List<BankAttestation> attestations)
    {
        const string id = "reconcile.math";
        var stored = statement.Reconciliation;
        try
        {
            var computed = Reconciler.Compute(attestations.Select(a => a.LedgerBalance), stored.Items, statement.Tree.RootSum, stored.Receivables, stored.Policy);
            if (report.Require(id, Reconciler.Matches(stored, computed.Section), Text(statement, $"The reconciliation differs from the recomputed one.")))
            {
                report.CoverageBpsUncapped = computed.CoverageBpsUncapped;
            }
        }
        catch (PobException ex) when (ex.Code == ErrorCodes.AmountOverflow)
        {
            report.Add(id, CheckOutcome.Fail, Text(statement, $"A reconciliation total is out of range."));
        }
    }

    private static void AddPasses(ReportBuilder report, params ReadOnlySpan<string> ids)
    {
        foreach (var id in ids)
        {
            report.Add(id, CheckOutcome.Pass);
        }
    }

    private static string Text(Statement statement, FormattableString detail) => Invariant($"Statement {statement.Log.Seq}: {Invariant(detail)}");

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
