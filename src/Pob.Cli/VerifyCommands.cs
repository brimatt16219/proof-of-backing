using System.CommandLine;
using Pob.Chain;
using Pob.Core.Compact;
using Pob.Core.Files;
using Pob.Core.Reports;
using Pob.Verifier;

namespace Pob.Cli;

/// <summary><c>pob verify</c>: checks published data.</summary>
internal static class VerifyCommands
{
    public static Command Build(CliContext context) => new("verify", "Verifies published data.")
    {
        Onchain(context),
    };

    private static Command Onchain(CliContext context)
    {
        var programId = Options.Required("--program", "The program id.");
        var publicDir = Options.PublicDir();
        var registry = Options.Registry();
        var rpc = Options.Rpc();
        var fromSeq = new Option<long>("--from-seq") { Description = "The first sequence number to check.", DefaultValueFactory = _ => 0 };
        fromSeq.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<long>() < 0)
            {
                result.AddError("--from-seq must not be negative.");
            }
        });
        var command = new Command("onchain", "Checks every posted statement against the published files, and reports gaps and finality.")
        {
            programId, publicDir, registry, rpc, fromSeq,
        };
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, async () =>
        {
            var connection = await ChainConnection.ReadOnlyAsync(Options.RpcUri(parse.GetRequiredValue(rpc)), cancel).ConfigureAwait(false);
            var client = await RegistryClient.OpenAsync(connection, ChainAddress.Parse(parse.GetRequiredValue(registry)), cancel).ConfigureAwait(false);
            using var http = PublicSource.CreateClient();
            var id = parse.GetRequiredValue(programId);
            var files = PublicSource.OpenProgram(parse.GetRequiredValue(publicDir), id, http);
            var report = await new OnchainVerifier(files, client).VerifyAsync(id, parse.GetValue(fromSeq), context.Clock.GetUtcNow(), cancel).ConfigureAwait(false);
            return Write(context.Output, report);
        }));
        return command;
    }

    private static int Write(TextWriter output, VerificationReport report)
    {
        output.WriteLine($"Program: {report.ProgramId}");
        foreach (var check in report.Checks)
        {
            var name = check.Outcome == CheckOutcome.PendingOnchain ? "PENDING" : check.Outcome.ToString().ToUpperInvariant();
            output.WriteLine(check.Detail.Length == 0 ? $"{name,-8} {check.Id}" : $"{name,-8} {check.Id}: {check.Detail}");
        }
        output.WriteLine($"Status:  {report.Status.ToString().ToUpperInvariant()}");
        return (int)report.Status;
    }
}
