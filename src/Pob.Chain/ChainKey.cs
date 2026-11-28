using System.Text.RegularExpressions;
using Pob.Core;
using Pob.Core.Keys;

namespace Pob.Chain;

/// <summary>A testnet account key. It is read from a file or an environment variable and never shown.</summary>
public sealed partial class ChainKey
{
    /// <summary>The environment variable used when no key file is given.</summary>
    public const string EnvironmentVariable = "POB_CHAIN_KEY";

    private ChainKey(string hex) => Hex = hex;

    internal string Hex { get; }

    /// <summary>Loads a key from a file, or from <see cref="EnvironmentVariable"/> when no file is given.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatKey"/> when there is no usable key.</exception>
    public static ChainKey Load(string? path, Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (path is null)
        {
            return Parse(environment(EnvironmentVariable) ?? throw new PobException(ErrorCodes.FormatKey, $"Give a key file or set {EnvironmentVariable}."));
        }
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Chain key file not found.", path);
        }
        if (!OperatingSystem.IsWindows() && PemFileKeyStore.IsTooPermissive(File.GetUnixFileMode(path)))
        {
            throw new PobException(ErrorCodes.FormatKey, $"Chain key file {path} is readable by group or others; set mode 600.");
        }
        return Parse(File.ReadAllText(path));
    }

    /// <summary>Parses 64 hex characters, with or without 0x.</summary>
    public static ChainKey Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var match = Shape().Match(text.Trim());
        return match.Success
            ? new ChainKey(match.Groups[1].Value)
            : throw new PobException(ErrorCodes.FormatKey, "A chain key is 64 hex characters.");
    }

    [GeneratedRegex(@"\A(?:0x)?([0-9a-fA-F]{64})\z")]
    private static partial Regex Shape();
}
