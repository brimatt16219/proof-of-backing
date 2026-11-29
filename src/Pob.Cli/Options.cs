using System.CommandLine;
using Pob.Chain;
using Pob.Core;
using Pob.Core.Compact;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Onchain;
using Pob.Verifier;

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

    public static Option<string?> BankJwks() => new("--bank-jwks")
    {
        Description = "The bank's JWKS, as a file or web address. The bank's own address is safest. By default the fintech's copy is used.",
    };

    public static Option<int?> Quorum()
    {
        var option = new Option<int?>("--quorum")
        {
            Description = "How many listed witnesses must have co-signed the newest checkpoint. The default is 1 if the program lists any. 0 skips the check.",
        };
        AddRange(option, 0, int.MaxValue);
        return option;
    }

    public static void AddRange(Option<int?> option, int min, int max) => option.Validators.Add(result =>
    {
        if (result.GetValueOrDefault<int?>() is { } value && (value < min || value > max))
        {
            result.AddError($"{option.Name} must be from {min} to {max}.");
        }
    });

    public static async Task<Jwks?> ReadKeysAsync(ParseResult parse, Option<string?> option, HttpClient http, CancellationToken cancel) =>
        parse.GetValue(option) is { } location ? ProgramFiles.ParseKeys(await FileOrUrl.ReadAsync(location, http, cancel).ConfigureAwait(false)) : null;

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

/// <summary>The optional <c>--rpc</c> and <c>--registry</c> pair of commands that can also work without a chain.</summary>
internal sealed class ChainOptions
{
    public Option<string?> Rpc { get; } = new("--rpc") { Description = "The chain endpoint. With it, the statement is also compared with the registry." };

    public Option<string?> Registry { get; } = new("--registry") { Description = "The registry contract address, used with --rpc." };

    public void RequireBoth(Command command) => command.Validators.Add(result =>
    {
        if (result.GetValue(Rpc) is null != result.GetValue(Registry) is null)
        {
            result.AddError("--rpc and --registry must be used together.");
        }
    });

    public async Task<IRegistryReader?> OpenAsync(ParseResult parse, CancellationToken cancel) =>
        parse.GetValue(Rpc) is { } rpc ? await OpenAsync(rpc, parse.GetValue(Registry)!, cancel).ConfigureAwait(false) : null;

    public static async Task<IRegistryReader> OpenAsync(string rpc, string registry, CancellationToken cancel)
    {
        var connection = await ChainConnection.ReadOnlyAsync(Options.RpcUri(rpc), cancel).ConfigureAwait(false);
        return await RegistryClient.OpenAsync(connection, ChainAddress.Parse(registry), cancel).ConfigureAwait(false);
    }
}

/// <summary>The verifier's own policy. A value that is not given does not tighten the statement's policy.</summary>
internal sealed class LocalPolicyOptions
{
    public LocalPolicyOptions()
    {
        Options.AddRange(Floor, 0, 10000);
        Options.AddRange(Items, 0, 10000);
    }

    public Option<int?> Floor { get; } = new("--warn-floor-bps") { Description = "Your own coverage floor in basis points. It applies when it is stricter." };

    public Option<int?> Items { get; } = new("--max-reconciling-bps") { Description = "Your own reconciling item limit in basis points. It applies when it is stricter." };

    public VerifySettings Settings(ParseResult parse, CliContext context)
    {
        var floor = parse.GetValue(Floor);
        var items = parse.GetValue(Items);
        return new VerifySettings(context.Clock.GetUtcNow(), floor is null && items is null ? null : new Policy(floor ?? 0, items ?? 10000));
    }
}
