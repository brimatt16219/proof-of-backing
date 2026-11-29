using System.CommandLine;
using Pob.Core;

namespace Pob.Cli;

/// <summary>
/// Builds and runs the <c>pob</c> command tree.
/// </summary>
internal static class PobApp
{
    /// <summary>
    /// Builds the root command.
    /// </summary>
    public static RootCommand BuildRoot(CliContext context) =>
        new($"Proof of Backing ({ProtocolVersion.Current}): publish and verify daily proofs that fintech balances are held at the partner bank.")
        {
            PublishCommand.Build(context),
            ChainCommands.Build(context),
            VerifyCommands.Build(context),
            WitnessCommands.Build(context),
            EscrowCommands.Build(context),
            AuditCommand.Build(context),
        };

    /// <summary>
    /// Parses and runs the command line.
    /// </summary>
    public static async Task<int> RunAsync(string[] args, CliContext context)
    {
        var parse = BuildRoot(context).Parse(args);
        if (parse.Errors.Count > 0)
        {
            foreach (var error in parse.Errors)
            {
                await context.Error.WriteLineAsync($"error usage: {error.Message}").ConfigureAwait(false);
            }
            return ExitCodes.Usage;
        }
        var config = new InvocationConfiguration { Output = context.Output, Error = context.Error, EnableDefaultExceptionHandler = false };
        try
        {
            return await parse.InvokeAsync(config).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The default handler exits with 1, which would read as WARN.
            await context.Error.WriteLineAsync($"error internal: {ex}").ConfigureAwait(false);
            return ExitCodes.Internal;
        }
    }
}
