using System.CommandLine;
using System.Text;
using Pob.Chain;
using Pob.Core;
using Pob.Core.Compact;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;
using Pob.Core.Onchain;
using Pob.Publisher;

namespace Pob.Cli;

/// <summary><c>pob chain</c>: deploys the contracts, registers banks and programs, and posts statements.</summary>
internal static class ChainCommands
{
    public static Command Build(CliContext context) => new("chain", "Works with the onchain registry. Transactions go only to a local Anvil chain or Base Sepolia.")
    {
        Deploy(context),
        RegisterBank(context),
        ApproveProgram(context),
        RegisterProgram(context),
        Post(context),
    };

    private static Command Deploy(CliContext context)
    {
        var rpc = Options.Rpc();
        var key = Options.ChainKeyFile();
        var command = new Command("deploy", "Deploys the bank directory and the registry.") { rpc, key };
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, async () =>
        {
            var connection = await SendingAsync(context, parse.GetRequiredValue(rpc), parse.GetValue(key), cancel).ConfigureAwait(false);
            var client = await RegistryClient.DeployAsync(connection, cancel).ConfigureAwait(false);
            context.Output.WriteLine($"Chain:     {connection.ChainId}");
            context.Output.WriteLine($"Directory: {client.Directory}");
            context.Output.WriteLine($"Registry:  {client.Registry}");
            return ExitCodes.Pass;
        }));
        return command;
    }

    private static Command RegisterBank(CliContext context)
    {
        var rpc = Options.Rpc();
        var registry = Options.Registry();
        var key = Options.ChainKeyFile();
        var bankKey = Options.Required("--bank-key", "The bank's private key PEM file.");
        var url = Options.Required("--jwks-url", "The address where the bank publishes its keys.");
        var command = new Command("register-bank", "Registers a bank's first key.") { rpc, registry, key, bankKey, url };
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, async () =>
        {
            if (!Uri.TryCreate(parse.GetRequiredValue(url), UriKind.Absolute, out var jwksUrl))
            {
                throw new PobException(ErrorCodes.PublishInput, "--jwks-url must be an absolute address.");
            }
            var connection = await SendingAsync(context, parse.GetRequiredValue(rpc), parse.GetValue(key), cancel).ConfigureAwait(false);
            var client = await RegistryClient.OpenAsync(connection, ChainAddress.Parse(parse.GetRequiredValue(registry)), cancel).ConfigureAwait(false);
            using var signer = new PemFileKeyStore().OpenSigner(parse.GetRequiredValue(bankKey));
            var message = client.BankMessage(signer.PublicKey, jwksUrl);
            var hash = await client.RegisterBankAsync(signer.PublicKey, message, CompactSignature.Sign(message.Preimage(), signer), cancel).ConfigureAwait(false);
            context.Output.WriteLine($"Bank id:     {Hex.Encode(message.BankId.Span)}");
            context.Output.WriteLine($"Transaction: {hash}");
            return ExitCodes.Pass;
        }));
        return command;
    }

    private static Command ApproveProgram(CliContext context)
    {
        var rpc = Options.Rpc();
        var registry = Options.Registry();
        var publicDir = Options.PublicDir();
        var programId = Options.Required("--program", "The program id.");
        var poster = Options.Required("--poster", "The account address that will post.");
        var bankKey = Options.Required("--bank-key", "The bank's private key PEM file.");
        var bankId = new Option<string?>("--bank-id") { Description = "The bank's onchain id. Needed after a key rotation; by default it comes from the key." };
        var output = Options.Required("--out", "The approval file to write.");
        var command = new Command("approve-program", "Run by the bank: agrees to a program's accounts, policy, fintech key and poster.")
        {
            rpc, registry, publicDir, programId, poster, bankKey, bankId, output,
        };
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, async () =>
        {
            var connection = await ChainConnection.ReadOnlyAsync(Options.RpcUri(parse.GetRequiredValue(rpc)), cancel).ConfigureAwait(false);
            var client = await RegistryClient.OpenAsync(connection, ChainAddress.Parse(parse.GetRequiredValue(registry)), cancel).ConfigureAwait(false);
            using var http = PublicSource.CreateClient();
            var files = PublicSource.OpenProgram(parse.GetRequiredValue(publicDir), parse.GetRequiredValue(programId), http);
            var program = ProgramPublic.Parse(await files.ReadAsync(PublicPaths.Program, cancel).ConfigureAwait(false));
            var fintech = Jwks.Parse(Encoding.UTF8.GetString(await files.ReadAsync(PublicPaths.FintechJwks, cancel).ConfigureAwait(false)));
            using var signer = new PemFileKeyStore().OpenSigner(parse.GetRequiredValue(bankKey));
            var id = parse.GetValue(bankId) is { } text ? Hex.Decode(text, 32) : ChainMessages.BankId(signer.PublicKey);
            var message = client.ProgramMessage(program, ChainAddress.Parse(parse.GetRequiredValue(poster)), fintech.Keys[^1], id);
            var approval = new ProgramApproval(program.ProgramId, Hex.Encode(id), message.Poster, CompactSignature.Sign(message.Preimage(), signer));
            SafeFiles.Create(parse.GetRequiredValue(output), approval.ToCanonicalJson());
            context.Output.WriteLine($"Approved {program.ProgramId} for {message.Poster}");
            return ExitCodes.Pass;
        }));
        return command;
    }

    private static Command RegisterProgram(CliContext context)
    {
        var rpc = Options.Rpc();
        var registry = Options.Registry();
        var key = Options.ChainKeyFile();
        var program = Options.Required("--program", "Program configuration file.");
        var approval = Options.Required("--bank-approval", "The bank's approval file.");
        var command = new Command("register-program", "Run by the fintech: creates the program onchain.") { rpc, registry, key, program, approval };
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, async () =>
        {
            using var loaded = LoadedProgram.Load(parse.GetRequiredValue(program), new PemFileKeyStore());
            var agreed = ProgramApproval.Parse(await File.ReadAllBytesAsync(parse.GetRequiredValue(approval), cancel).ConfigureAwait(false));
            var connection = await SendingAsync(context, parse.GetRequiredValue(rpc), parse.GetValue(key), cancel).ConfigureAwait(false);
            if (agreed.ProgramId != loaded.Public.ProgramId || agreed.Poster != connection.Sender)
            {
                throw new PobException(ErrorCodes.ChainProgram, "The bank's approval is for another program or poster.");
            }
            var client = await RegistryClient.OpenAsync(connection, ChainAddress.Parse(parse.GetRequiredValue(registry)), cancel).ConfigureAwait(false);
            var message = client.ProgramMessage(loaded.Public, connection.Sender, loaded.Signer.PublicKey, Hex.Decode(agreed.BankId, 32));
            var (id, hash) = await client.RegisterProgramAsync(message, CompactSignature.Sign(message.Preimage(), loaded.Signer), agreed.Compact, cancel).ConfigureAwait(false);
            context.Output.WriteLine($"Registry id: {id}");
            context.Output.WriteLine($"Transaction: {hash}");
            return ExitCodes.Pass;
        }));
        return command;
    }

    private static Command Post(CliContext context)
    {
        var rpc = Options.Rpc();
        var registry = Options.Registry();
        var key = Options.ChainKeyFile();
        var statement = Options.Required("--statement", "Statement file.");
        var fintechJwks = Options.Required("--fintech-jwks", "The fintech's JWKS file.");
        var bankJwks = Options.Required("--bank-jwks", "The bank's JWKS file.");
        var command = new Command("post", "Posts a statement and its attestations, and waits until they are included.")
        {
            rpc, registry, key, statement, fintechJwks, bankJwks,
        };
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, async () =>
        {
            var fintech = Jwks.Parse(await File.ReadAllTextAsync(parse.GetRequiredValue(fintechJwks), cancel).ConfigureAwait(false));
            var bank = Jwks.Parse(await File.ReadAllTextAsync(parse.GetRequiredValue(bankJwks), cancel).ConfigureAwait(false));
            var jws = PobJws.Verify(await File.ReadAllTextAsync(parse.GetRequiredValue(statement), cancel).ConfigureAwait(false), JwsTypes.Statement, fintech);
            if (!jws.IsValid)
            {
                throw new PobException(jws.FailureCode!, jws.Detail);
            }
            var parsed = Statement.Parse(jws.Payload);
            var connection = await SendingAsync(context, parse.GetRequiredValue(rpc), parse.GetValue(key), cancel).ConfigureAwait(false);
            var client = await RegistryClient.OpenAsync(connection, ChainAddress.Parse(parse.GetRequiredValue(registry)), cancel).ConfigureAwait(false);
            var program = await ProgramLocator.FindAsync(client, parsed.ProgramId, fintech, bank, cancel).ConfigureAwait(false);
            var hash = await client.PostAsync(program.RegistryId, parsed, bank, cancel).ConfigureAwait(false);
            context.Output.WriteLine($"Posted {parsed.ProgramId} day {parsed.Log.Seq} with status {parsed.Reconciliation.Status.ToString().ToUpperInvariant()}");
            context.Output.WriteLine($"Registry id: {program.RegistryId}");
            context.Output.WriteLine($"Transaction: {hash}");
            return ExitCodes.Pass;
        }));
        return command;
    }

    private static async Task<ChainConnection> SendingAsync(CliContext context, string rpc, string? keyFile, CancellationToken cancel) =>
        await ChainConnection.SendingAsync(Options.RpcUri(rpc), ChainKey.Load(keyFile, context.Environment), cancel).ConfigureAwait(false);
}
