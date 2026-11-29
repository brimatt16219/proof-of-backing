using System.CommandLine;
using Pob.Chain;
using Pob.Core;

namespace Pob.Cli;

/// <summary>Options shared by several commands.</summary>
internal static class Options
{
    public static Option<string> Required(string name, string description) => new(name) { Description = description, Required = true };

    public static Option<string> Rpc() => Required("--rpc", "The chain endpoint.");

    public static Option<string> Registry() => Required("--registry", "The registry contract address.");

    public static Option<string> PublicDir() => Required("--public-dir", "The public folder or its web address.");

    public static Option<string?> ChainKeyFile() => new("--key")
    {
        Description = $"File with the testnet account key. By default the key comes from {ChainKey.EnvironmentVariable}.",
    };

    public static Option<long> NotNegative(string name, string description)
    {
        var option = new Option<long>(name) { Description = description, DefaultValueFactory = _ => 0 };
        option.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<long>() < 0)
            {
                result.AddError($"{name} must not be negative.");
            }
        });
        return option;
    }

    public static Uri RpcUri(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri
            : throw new PobException(ErrorCodes.ChainRpc, "--rpc must be an http or https address.");
}
