using System.CommandLine;
using Pob.Core;

namespace Pob.Cli;

/// <summary>Runs a command body and turns known failures into messages and exit codes.</summary>
internal static class CommandRunner
{
    public static async Task<int> RunAsync(CliContext context, ParseResult parse, Func<CommandOutput, Task<int>> body)
    {
        var output = new CommandOutput(context, parse);
        return output.Finish(await RunBodyAsync(output, body).ConfigureAwait(false));
    }

    private static async Task<int> RunBodyAsync(CommandOutput output, Func<CommandOutput, Task<int>> body)
    {
        try
        {
            return await body(output).ConfigureAwait(false);
        }
        catch (PobException ex)
        {
            output.Error(ex.Code, ex.Message);
            return ex.Code == ErrorCodes.Internal ? ExitCodes.Internal : ExitCodes.Invalid;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            output.Error(ErrorCodes.Usage, ex.Message);
            return ExitCodes.Usage;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            output.Error(ErrorCodes.Internal, ex.Message);
            return ExitCodes.Internal;
        }
    }
}
