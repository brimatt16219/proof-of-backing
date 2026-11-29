using Pob.Core;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Log;
using Pob.Core.Onchain;
using Pob.Core.Reports;
using Pob.Core.Tree;

namespace Pob.Verifier;

/// <summary>The result of a customer check.</summary>
/// <param name="Report">The report.</param>
/// <param name="Statement">The statement the proof belongs to, or null.</param>
/// <param name="Balance">The customer's balance in the tree, or null when the report is INVALID.</param>
/// <param name="BankName">The bank's name from its attestations, or null when the report is INVALID.</param>
public sealed record ProofResult(VerificationReport Report, Statement? Statement, Amount? Balance, string? BankName);

/// <summary>
/// The full customer check (spec section 3): the proof, its statement, and that everyone sees the same statement,
/// through the registry or through the file log and its witnesses.
/// </summary>
/// <param name="openProgram">Opens the public files of a program by its id.</param>
/// <param name="reader">The registry, or null to use the file log.</param>
public sealed class ProofVerifier(Func<string, IPublicSource> openProgram, IRegistryReader? reader = null)
{
    private static readonly string[] PathChecks =
        ["proof.account", "proof.format", "proof.path_length", "proof.leaf_index", "proof.overflow", "proof.root_match"];

    /// <summary>The bank's keys from its own address, or null for the published mirror.</summary>
    public Jwks? BankKeys { get; init; }

    /// <summary>The witnesses to trust, or null for the program's listed ones.</summary>
    public IReadOnlyList<ProgramWitness>? KnownWitnesses { get; init; }

    /// <summary>How many witnesses are needed without a registry. Null means one if there are any, as in <see cref="LogVerifier"/>.</summary>
    public int? Quorum { get; init; }

    /// <summary>Checks a proof file.</summary>
    /// <param name="proofFile">The proof file.</param>
    /// <param name="customerRef">The customer's own reference, from the app and never from the proof.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="PobException">When the program description or keys cannot be read.</exception>
    public async Task<ProofResult> VerifyAsync(ReadOnlyMemory<byte> proofFile, string customerRef, VerifySettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var report = new ReportBuilder();
        InclusionProof proof;
        try
        {
            proof = InclusionProof.Parse(proofFile);
        }
        catch (PobException ex)
        {
            report.Add("proof.format", CheckOutcome.Fail, ex.Message);
            return new ProofResult(report.Build(settings.Now, ProtocolVersion.DotnetVerifier), null, null, null);
        }
        report.ProgramId = proof.ProgramId;
        report.AsOf = proof.AsOf;

        Statement? statement = null;
        string? bankName = null;
        try
        {
            var files = openProgram(proof.ProgramId);
            var program = await ProgramFiles.LoadAsync(files, BankKeys, cancellationToken).ConfigureAwait(false);
            if (await LogChecks.FindAsync(files, proof.ProgramId, program.FintechKeys, e => e.StatementId == proof.StatementId, proof.AsOf, cancellationToken).ConfigureAwait(false) is not { } day)
            {
                throw new PobException("proof.statement", "No published statement has the id in the proof.");
            }
            statement = day.Statement;
            report.StatementId = proof.StatementId;
            report.Require("proof.statement", statement.AsOf.Text == proof.AsOf.Text, "The proof has another cutoff than its statement.");
            LogChecks.AddDayPasses(report);
            StatementVerifier.CheckCompact(report, statement, day.Kid, program.FintechKeys);
            bankName = StatementVerifier.CheckContent(report, statement, program);
            StatementVerifier.CheckStatus(report, statement, settings.LocalPolicy);
            StatementVerifier.CheckTimeliness(report, statement);
            StatementVerifier.CheckStaleness(report, statement, settings.Now);
            CheckPath(report, proof, customerRef, statement);
            await CheckSharedViewAsync(report, files, program, day, cancellationToken).ConfigureAwait(false);
        }
        catch (PobException ex) when (CheckCatalog.Find(ex.Code) is not null)
        {
            report.Add(ex.Code, CheckOutcome.Fail, ex.Message);
        }
        var result = report.Build(settings.Now, ProtocolVersion.DotnetVerifier);
        return result.Status == ReportStatus.Invalid
            ? new ProofResult(result, statement, null, null)
            : new ProofResult(result, statement, proof.Path.Balance, bankName);
    }

    /// <summary>Checks the path from the customer's leaf to the statement's root.</summary>
    internal static void CheckPath(ReportBuilder report, InclusionProof proof, string customerRef, Statement statement)
    {
        var code = InclusionVerifier.Check(proof.Path, statement.ProgramId, customerRef, statement.Tree);
        if (code is null)
        {
            foreach (var id in PathChecks)
            {
                report.Add(id, CheckOutcome.Pass);
            }
            return;
        }
        report.Add("proof.format", CheckOutcome.Pass);
        report.Add(code, CheckOutcome.Fail, code switch
        {
            ErrorCodes.ProofAccount => "The proof is for another customer.",
            ErrorCodes.ProofPathLength => "The path length does not match the tree size.",
            ErrorCodes.ProofLeafIndex => "The leaf index is outside the tree.",
            ErrorCodes.ProofOverflow => "A sum along the path is out of range.",
            _ => "The path does not lead to the statement's root.",
        });
    }

    /// <summary>A statement that is not onchain yet is checked through the file log as well, because nothing onchain protects it.</summary>
    private async Task CheckSharedViewAsync(ReportBuilder report, IPublicSource files, ProgramFiles program, LogDay day, CancellationToken cancellationToken)
    {
        if (reader is not null && await OnchainVerifier.CheckOneAsync(report, reader, program, day.Statement, mayBePending: true, cancellationToken).ConfigureAwait(false))
        {
            return;
        }
        var latest = await LogChecks.LatestAsync(files, program, cancellationToken).ConfigureAwait(false);
        await LogChecks.WalkAsync(report, files, program, day.Link.Seq, latest.Payload, _ => { }, cancellationToken).ConfigureAwait(false);
        await LogChecks.QuorumAsync(report, files, latest.Payload, KnownWitnesses ?? program.Program.Witnesses, Quorum, cancellationToken).ConfigureAwait(false);
    }
}
