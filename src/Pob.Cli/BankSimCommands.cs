using System.CommandLine;
using Microsoft.Extensions.Hosting;
using Pob.BankSim;
using Pob.Core.Keys;

namespace Pob.Cli;

/// <summary><c>pob bank-sim</c>: the simulated bank.</summary>
internal static class BankSimCommands
{
    public static Command Build(CliContext context) => new("bank-sim", "Simulated bank for demos and tests.")
    {
        Serve(context),
    };

    private static Command Serve(CliContext context)
    {
        var state = Options.Required("--state", "The bank state file.");
        var port = new Option<int?>("--port") { Description = "The port on the local machine. 0 picks a free one.", Required = true };
        Options.AddRange(port, 0, 65535);
        var command = new Command("serve", "Serves the simulated bank on this machine until stopped.") { state, port };
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, parse, async o =>
        {
            var path = parse.GetRequiredValue(state);
            using var bank = BankStateFile.Open(path, new PemFileKeyStore(), context.Clock, context.Entropy);
            var app = BankApp.Build(bank, parse.GetRequiredValue(port)!.Value, context.Clock, () => BankStateFile.SaveBalances(path, bank));
            await using (app.ConfigureAwait(false))
            {
                await app.StartAsync(cancel).ConfigureAwait(false);
                o.Field("bank_id", "Bank:    ", bank.BankId);
                o.Field("address", "Address: ", app.Urls.Single());
                o.Flush();
                using var stopped = cancel.Register(app.Lifetime.StopApplication);
                await app.WaitForShutdownAsync(CancellationToken.None).ConfigureAwait(false);
            }
            return ExitCodes.Pass;
        }));
        return command;
    }
}
