using Pob.Core.Crypto;

namespace Pob.Cli;

/// <summary>Everything commands need from the outside, so that tests can replace it.</summary>
internal sealed record CliContext(TextWriter Output, TextWriter Error, TimeProvider Clock, IEntropySource Entropy)
{
    /// <summary>Reads an environment variable.</summary>
    public Func<string, string?> Environment { get; init; } = System.Environment.GetEnvironmentVariable;

    /// <summary>Sets the text color, or resets it with null. Null when the output is not a terminal.</summary>
    public Action<ConsoleColor?>? SetColor { get; init; }

    public static CliContext Create(TextWriter output, TextWriter error, Action<ConsoleColor?>? setColor = null) =>
        new(output, error, TimeProvider.System, new SystemEntropySource()) { SetColor = setColor };
}
