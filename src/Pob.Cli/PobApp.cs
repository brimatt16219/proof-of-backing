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
    public static RootCommand BuildRoot()
    {
        return new RootCommand($"Proof of Backing ({ProtocolVersion.Current}): publish and verify daily proofs that fintech balances are held at the partner bank.");
    }

    /// <summary>
    /// Parses and runs the command line, writing to the given streams.
    /// </summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        var root = BuildRoot();
        var config = new InvocationConfiguration { Output = output, Error = error };
        return await root.Parse(args).InvokeAsync(config).ConfigureAwait(false);
    }
}
