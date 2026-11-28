using Pob.Core.Crypto;

namespace Pob.Cli;

/// <summary>Everything commands need from the outside, so that tests can replace it.</summary>
internal sealed record CliContext(TextWriter Output, TextWriter Error, TimeProvider Clock, IEntropySource Entropy)
{
    /// <summary>Reads an environment variable.</summary>
    public Func<string, string?> Environment { get; init; } = System.Environment.GetEnvironmentVariable;

    public static CliContext Create(TextWriter output, TextWriter error) => new(output, error, TimeProvider.System, new SystemEntropySource());
}
