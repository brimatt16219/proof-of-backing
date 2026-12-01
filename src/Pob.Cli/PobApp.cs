using System.CommandLine;
using System.Text;
using System.Text.Json.Nodes;
using Pob.Core;
using Pob.Core.Json;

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
            KeysCommands.Build(context),
            ProgramCommands.Build(context),
            PublishCommand.Build(context),
            ChainCommands.Build(context),
            VerifyCommands.Build(context),
            AuditCommand.Build(context),
            WitnessCommands.Build(context),
            EscrowCommands.Build(context),
            BankSimCommands.Build(context),
            VectorsCommands.Build(context),
            DemoCommands.Build(context),
            GlobalOptions.Json,
            GlobalOptions.Quiet,
            GlobalOptions.NoColor,
        };

    /// <summary>
    /// Parses and runs the command line.
    /// </summary>
    public static async Task<int> RunAsync(string[] args, CliContext context, CancellationToken cancellationToken = default)
    {
        var parse = BuildRoot(context).Parse(args);
        if (parse.Errors.Count > 0)
        {
            return await FailAsync(args, context, ErrorCodes.Usage, string.Join(" ", parse.Errors.Select(e => e.Message)), ExitCodes.Usage).ConfigureAwait(false);
        }
        var config = new InvocationConfiguration { Output = context.Output, Error = context.Error, EnableDefaultExceptionHandler = false };
        try
        {
            return await parse.InvokeAsync(config, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The default handler exits with 1, which would read as WARN.
            return await FailAsync(args, context, ErrorCodes.Internal, ex.ToString(), ExitCodes.Internal).ConfigureAwait(false);
        }
    }

    /// <summary>Reports a failure outside a command, where the parsed options may not be usable.</summary>
    private static async Task<int> FailAsync(string[] args, CliContext context, string code, string message, int exitCode)
    {
        await context.Error.WriteLineAsync($"error {code}: {message}").ConfigureAwait(false);
        if (args.Contains(GlobalOptions.Json.Name, StringComparer.Ordinal))
        {
            var json = new JsonObject { ["error"] = new JsonObject { ["code"] = code, ["message"] = message }, ["exit_code"] = exitCode };
            await context.Output.WriteLineAsync(Encoding.UTF8.GetString(CanonicalJson.Serialize(json))).ConfigureAwait(false);
        }
        return exitCode;
    }
}
