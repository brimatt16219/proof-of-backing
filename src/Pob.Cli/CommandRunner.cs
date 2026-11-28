using Pob.Core;

namespace Pob.Cli;

/// <summary>Runs a command body and turns known failures into messages and exit codes.</summary>
internal static class CommandRunner
{
    public static async Task<int> RunAsync(CliContext context, Func<Task<int>> body)
    {
        try
        {
            return await body().ConfigureAwait(false);
        }
        catch (PobException ex)
        {
            await context.Error.WriteLineAsync($"error {ex.Code}: {ex.Message}").ConfigureAwait(false);
            return ex.Code == ErrorCodes.Internal ? ExitCodes.Internal : ExitCodes.Invalid;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            await context.Error.WriteLineAsync($"error usage: {ex.Message}").ConfigureAwait(false);
            return ExitCodes.Usage;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await context.Error.WriteLineAsync($"error internal: {ex.Message}").ConfigureAwait(false);
            return ExitCodes.Internal;
        }
    }
}
