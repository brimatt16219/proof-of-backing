using System.CommandLine;
using System.Globalization;
using System.Text;
using Pob.Core;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Log;
using Pob.Publisher;
using Pob.Witness;

namespace Pob.Cli;

/// <summary><c>pob witness</c>: the optional witness mode.</summary>
internal static class WitnessCommands
{
    public static Command Build(CliContext context) => new("witness", "Optional witness mode: co-signs logs and finds forks.")
    {
        Cosign(context),
        CheckEvidence(context),
    };

    private static Command Cosign(CliContext context)
    {
        var publicDir = Options.PublicDir();
        var programId = Options.Required("--program", "The program id.");
        var state = Options.Required("--state", "The witness state file.");
        var key = Options.Required("--key", "The witness's private key PEM file.");
        var witnessId = Options.Required("--id", "The witness id.");
        var output = Options.Required("--out", "The public folder to write the co-signature to, or any folder to hand over.");
        var evidence = Options.Required("--evidence-out", "The folder for fork evidence.");
        var command = new Command("cosign", "Co-signs the newest checkpoint if it extends everything co-signed before, or writes fork evidence.")
        {
            publicDir, programId, state, key, witnessId, output, evidence,
        };
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, parse, async o =>
        {
            var id = parse.GetRequiredValue(programId);
            using var http = PublicSource.CreateClient();
            using var signer = new PemFileKeyStore().OpenSigner(parse.GetRequiredValue(key));
            using var store = WitnessStore.Open(parse.GetRequiredValue(state), parse.GetRequiredValue(witnessId));
            var result = await new CheckpointWitness(store, signer, context.Clock, fork => SaveEvidence(o, parse.GetRequiredValue(evidence), fork))
                .CosignAsync(PublicSource.OpenProgram(parse.GetRequiredValue(publicDir), id, http), id, cancel).ConfigureAwait(false);
            if (result.Cosignature is { } cosignature)
            {
                return Save(o, Path.Combine(parse.GetRequiredValue(output), PublicPaths.ProgramFolder(id), PublicPaths.Cosignature(result.Seq, store.State.WitnessId)), cosignature, result.Seq);
            }
            o.Set("seq", result.Seq);
            o.Error("witness.refused", result.Detail);
            return ExitCodes.Invalid;
        }));
        return command;
    }

    private static void SaveEvidence(CommandOutput o, string folder, ForkEvidence fork)
    {
        // Evidence that a stopped run already wrote for this position is kept.
        var path = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"fork-{fork.ProgramId}-{fork.Seq}.json"));
        if (!File.Exists(path))
        {
            SafeFiles.Create(path, fork.ToCanonicalJson());
        }
        o.Field("evidence_file", "Fork evidence: ", path);
    }

    private static int Save(CommandOutput o, string path, string cosignature, long seq)
    {
        o.Set("seq", seq);
        o.Set("cosignature_file", path);
        if (File.Exists(path))
        {
            o.Line($"Checkpoint {seq} was co-signed before");
        }
        else
        {
            SafeFiles.Create(path, Encoding.ASCII.GetBytes(cosignature));
            o.Line($"Co-signed checkpoint {seq}");
        }
        return ExitCodes.Pass;
    }

    private static Command CheckEvidence(CliContext context)
    {
        var evidence = Options.Required("--evidence", "The fork evidence file.");
        var keys = Options.Required("--fintech-jwks", "The fintech's JWKS file.");
        var command = new Command("check-evidence", "Checks that fork evidence proves two signed checkpoints for one position.") { evidence, keys };
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, parse, async o =>
        {
            var fork = ForkEvidence.Parse(await File.ReadAllBytesAsync(parse.GetRequiredValue(evidence), cancel).ConfigureAwait(false));
            var problem = ForkEvidenceCheck.Check(fork, Jwks.Parse(await File.ReadAllTextAsync(parse.GetRequiredValue(keys), cancel).ConfigureAwait(false)));
            if (problem is not null)
            {
                throw new PobException("log.checkpoint", problem);
            }
            o.Set("program_id", fork.ProgramId);
            o.Set("seq", fork.Seq);
            o.Line($"Proven: two different checkpoints were signed for {fork.ProgramId} at position {fork.Seq}");
            return ExitCodes.Pass;
        }));
        return command;
    }
}
