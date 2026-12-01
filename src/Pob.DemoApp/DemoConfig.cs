using System.Text.Json;
using System.Text.Json.Serialization;
using Pob.Core;

namespace Pob.DemoApp;

/// <summary>The app's configuration file. It is not a protocol format. Relative paths start at its folder.</summary>
public sealed record DemoConfig
{
    /// <summary>The program whose customers sign in.</summary>
    [JsonPropertyName("program_id")]
    public required string ProgramId { get; init; }

    /// <summary>The public output folder of the publisher.</summary>
    [JsonPropertyName("public_dir")]
    public required string PublicDir { get; init; }

    /// <summary>The private folder with customer proofs.</summary>
    [JsonPropertyName("proofs_dir")]
    public required string ProofsDir { get; init; }

    /// <summary>The private file with customers and their passkeys.</summary>
    [JsonPropertyName("customers_file")]
    public required string CustomersFile { get; init; }

    /// <summary>The chain endpoint the browser reads, or null for the file log only.</summary>
    [JsonPropertyName("rpc_url")]
    public string? RpcUrl { get; init; }

    /// <summary>The registry contract, needed with <see cref="RpcUrl"/>.</summary>
    [JsonPropertyName("registry")]
    public string? Registry { get; init; }

    /// <summary>Where the bank publishes its keys, or null for the published mirror.</summary>
    [JsonPropertyName("bank_jwks_url")]
    public string? BankJwksUrl { get; init; }

    /// <summary>Loads a configuration and makes its paths absolute.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatJson"/> when the file is malformed.</exception>
    public static DemoConfig Load(string path)
    {
        DemoConfig config;
        try
        {
            config = JsonSerializer.Deserialize<DemoConfig>(File.ReadAllBytes(path), JsonSerializerOptions.Strict)
                ?? throw new PobException(ErrorCodes.FormatJson, $"{path} is empty.");
        }
        catch (JsonException ex)
        {
            throw new PobException(ErrorCodes.FormatJson, $"{path} is not a valid configuration: {ex.Message}", ex);
        }
        if (config.RpcUrl is null != config.Registry is null)
        {
            throw new PobException(ErrorCodes.FormatJson, $"{path} must have both rpc_url and registry, or neither.");
        }
        foreach (var url in new[] { config.RpcUrl, config.BankJwksUrl })
        {
            if (url is not null && !(Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)))
            {
                throw new PobException(ErrorCodes.FormatJson, $"{path} has an address that is not http or https.");
            }
        }
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return config with
        {
            PublicDir = Path.GetFullPath(config.PublicDir, folder),
            ProofsDir = Path.GetFullPath(config.ProofsDir, folder),
            CustomersFile = Path.GetFullPath(config.CustomersFile, folder),
        };
    }
}
