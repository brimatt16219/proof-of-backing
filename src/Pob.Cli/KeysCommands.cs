using System.CommandLine;
using Pob.Core.Json;
using Pob.Core.Keys;
using Pob.Publisher;

namespace Pob.Cli;

/// <summary><c>pob keys</c>: creates keys.</summary>
internal static class KeysCommands
{
    private const string Signing = "signing";
    private const string Escrow = "escrow";

    public static Command Build(CliContext context) => new("keys", "Creates keys.")
    {
        Generate(context),
    };

    private static Command Generate(CliContext context)
    {
        var name = Options.Required("--name", "The file name without an extension, such as fintech, bank or escrow.");
        name.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<string>() is { } text && (text.Length is 0 or > 64 || !text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            {
                result.AddError("--name must be 1 to 64 letters, digits, hyphens or underscores.");
            }
        });
        var output = Options.Required("--out", "The folder for the key files.");
        var use = new Option<string>("--use")
        {
            Description = "What the key is for. An escrow key is a JWK without alg and use, so that it cannot be used to sign.",
            DefaultValueFactory = _ => Signing,
        };
        use.AcceptOnlyFromAmong(Signing, Escrow);
        var command = new Command("generate", "Creates a P-256 key pair: a private PEM file and a public JWKS or JWK. Never overwrites a file.") { name, output, use };
        command.SetAction((parse, _) => CommandRunner.RunAsync(context, parse, o =>
        {
            var isEscrow = parse.GetValue(use) == Escrow;
            var stem = Path.Combine(parse.GetRequiredValue(output), parse.GetRequiredValue(name));
            var privatePath = $"{stem}.private.pem";
            var publicPath = isEscrow ? $"{stem}.public.jwk.json" : $"{stem}.jwks.json";
            SafeFiles.RequireNew([privatePath, publicPath]);

            using var signer = EcdsaSigner.Generate();
            var content = isEscrow
                ? CanonicalJson.Serialize((signer.PublicKey with { Kid = null, Alg = null, Use = null }).ToJsonNode())
                : new Jwks([signer.PublicKey]).ToCanonicalJson();
            Directory.CreateDirectory(parse.GetRequiredValue(output));
            signer.WritePrivatePem(privatePath);
            SafeFiles.Create(publicPath, content);
            o.Field("kid", "Key id:  ", signer.PublicKey.Thumbprint);
            o.Field("private_file", "Private: ", privatePath);
            o.Field("public_file", "Public:  ", publicPath);
            return Task.FromResult(ExitCodes.Pass);
        }));
        return command;
    }
}
