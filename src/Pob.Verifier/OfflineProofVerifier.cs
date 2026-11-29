using Pob.Core;
using Pob.Core.Formats;
using Pob.Core.Log;
using Pob.Core.Reports;

namespace Pob.Verifier;

/// <summary>Everything a customer's app needs to verify without reading anything else.</summary>
public sealed record OfflineProof
{
    /// <summary>The proof file.</summary>
    public required ReadOnlyMemory<byte> ProofFile { get; init; }

    /// <summary>The customer's own reference, from the app and never from the proof.</summary>
    public required string CustomerRef { get; init; }

    /// <summary>The signed statement.</summary>
    public required string StatementJws { get; init; }

    /// <summary>The signed checkpoint of the statement's position.</summary>
    public required string CheckpointJws { get; init; }

    /// <summary>Co-signatures of the checkpoint, in any order.</summary>
    public required IReadOnlyList<string> Cosignatures { get; init; }

    /// <summary>The witnesses to trust.</summary>
    public required IReadOnlyList<ProgramWitness> Witnesses { get; init; }

    /// <summary>How many witnesses are needed. 0 skips the check.</summary>
    public required int Quorum { get; init; }

    /// <summary>The program description and keys.</summary>
    public required ProgramFiles Files { get; init; }
}

/// <summary>
/// Verifies a proof, its statement and the checkpoint of its log entry, all given as input (spec section 10, <c>verifyInclusion</c>).
/// </summary>
/// <remarks>The log entry is rebuilt from the statement, so a checkpoint for any other entry fails.</remarks>
public static class OfflineProofVerifier
{
    /// <summary>Runs every check.</summary>
    public static VerificationReport Verify(OfflineProof input, VerifySettings settings)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(settings);
        var report = new ReportBuilder();
        InclusionProof proof;
        try
        {
            proof = InclusionProof.Parse(input.ProofFile);
        }
        catch (PobException ex)
        {
            report.Add("proof.format", CheckOutcome.Fail, ex.Message);
            return report.Build(settings.Now, ProtocolVersion.DotnetVerifier);
        }
        if (StatementVerifier.CheckAll(report, input.StatementJws, input.Files, settings) is { } statement)
        {
            report.Require(
                "proof.statement",
                proof.ProgramId == statement.ProgramId && proof.AsOf.Text == statement.AsOf.Text && proof.StatementId == report.StatementId,
                "The proof is for another program, cutoff or statement.");
            ProofVerifier.CheckPath(report, proof, input.CustomerRef, statement);
            CheckLog(report, input, statement);
        }
        return report.Build(settings.Now, ProtocolVersion.DotnetVerifier);
    }

    private static void CheckLog(ReportBuilder report, OfflineProof input, Statement statement)
    {
        const string id = "log.checkpoint";
        Checkpoint checkpoint;
        try
        {
            checkpoint = SignedCheckpoint.Open(input.CheckpointJws, statement.ProgramId, input.Files.FintechKeys).Payload;
        }
        catch (PobException ex) when (ex.Code == id)
        {
            report.Add(id, CheckOutcome.Fail, ex.Message);
            return;
        }
        var entry = new LogEntry(statement.ProgramId, statement.Log.Seq, statement.AsOf, report.StatementId!, statement.Log.PrevEntryHash);
        report.Require(id, checkpoint.Seq == entry.Seq && checkpoint.EntryHash == entry.EntryHash(), "The checkpoint is not for the statement's log entry.");
        if (input.Quorum > 0)
        {
            var count = WitnessQuorum.Count(checkpoint, input.Witnesses, input.Cosignatures);
            report.Require("log.witness_quorum", count >= input.Quorum, LogChecks.QuorumDetail(count, input.Quorum, checkpoint.Seq));
        }
    }
}
