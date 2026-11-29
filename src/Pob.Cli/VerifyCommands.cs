using System.CommandLine;
using System.Text;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Verifier;

namespace Pob.Cli;

/// <summary><c>pob verify</c>: checks published data.</summary>
internal static class VerifyCommands
{
    public static Command Build(CliContext context) => new("verify", "Verifies published data.")
    {
        Statement(context),
        Proof(context),
        Log(context),
        Onchain(context),
    };

    private static Command Statement(CliContext context)
    {
        var statement = Options.Required("--statement", "The signed statement, as a file or web address.");
        var programFile = new Option<string?>("--program-public") { Description = "The public program description, as a file or web address. By default it is found next to the statement." };
        var fintechKeys = new Option<string?>("--fintech-jwks") { Description = "The fintech's JWKS, as a file or web address. By default it is found next to the statement." };
        var bankKeys = new Option<string?>("--bank-jwks") { Description = "The bank's JWKS, as a file or web address. The bank's own address is safest. By default the fintech's copy is used." };
        var local = new LocalPolicyOptions();
        var command = new Command("statement", "Checks signatures, compact digests, attestations, reconciliation math and status.")
        {
            statement, programFile, fintechKeys, bankKeys, local.Floor, local.Items,
        };
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, parse, async o =>
        {
            using var http = PublicSource.CreateClient();
            var location = parse.GetRequiredValue(statement);
            Task<byte[]> Read(Option<string?> option, string publicPath) =>
                FileOrUrl.ReadAsync(parse.GetValue(option) ?? FileOrUrl.FromStatement(location, publicPath), http, cancel);

            var jws = Encoding.ASCII.GetString(await FileOrUrl.ReadAsync(location, http, cancel).ConfigureAwait(false));
            var files = new ProgramFiles(
                ProgramPublic.Parse(await Read(programFile, PublicPaths.Program).ConfigureAwait(false)),
                ProgramFiles.ParseKeys(await Read(fintechKeys, PublicPaths.FintechJwks).ConfigureAwait(false)),
                ProgramFiles.ParseKeys(await Read(bankKeys, PublicPaths.BankJwks).ConfigureAwait(false)));
            return o.Report(StatementVerifier.Verify(jws, files, local.Settings(parse, context)));
        }));
        return command;
    }

    private static Command Proof(CliContext context)
    {
        var proof = Options.Required("--proof", "The inclusion proof file.");
        var customerRef = Options.Required("--customer-ref", "The customer's own reference.");
        var publicDir = Options.PublicDir();
        var bankKeys = Options.BankJwks();
        var quorum = Options.Quorum();
        var chain = new ChainOptions();
        var local = new LocalPolicyOptions();
        var command = new Command("proof", "Full customer check: proof, statement, and the onchain root or the file log and witnesses.")
        {
            proof, customerRef, publicDir, bankKeys, quorum, chain.Rpc, chain.Registry, local.Floor, local.Items,
        };
        chain.RequireBoth(command);
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, parse, async o =>
        {
            using var http = PublicSource.CreateClient();
            var root = parse.GetRequiredValue(publicDir);
            var verifier = new ProofVerifier(id => PublicSource.OpenProgram(root, id, http), await chain.OpenAsync(parse, cancel).ConfigureAwait(false))
            {
                BankKeys = await Options.ReadKeysAsync(parse, bankKeys, http, cancel).ConfigureAwait(false),
                Quorum = parse.GetValue(quorum),
            };
            var file = await File.ReadAllBytesAsync(parse.GetRequiredValue(proof), cancel).ConfigureAwait(false);
            var result = await verifier.VerifyAsync(file, parse.GetRequiredValue(customerRef), local.Settings(parse, context), cancel).ConfigureAwait(false);
            var exit = o.Report(result.Report);
            if (result.Balance is { } balance)
            {
                o.Line($"Balance: {balance} {result.Statement!.Currency} (minor units) at {result.Statement.FintechName} as of {result.Statement.AsOf}");
                o.Set("balance", balance.ToString());
                o.Set("currency", result.Statement.Currency);
                o.Set("fintech_name", result.Statement.FintechName);
                o.Field("bank_name", "Bank:    ", result.BankName!);
            }
            if (!result.Report.Checks.Any(c => c.Id is "chain.statement_match" or "log.witness_quorum"))
            {
                o.Note("No chain and no witness was checked, so other customers may have been shown another statement.");
            }
            return exit;
        }));
        return command;
    }

    private static Command Log(CliContext context)
    {
        var programId = Options.Required("--program", "The program id.");
        var publicDir = Options.PublicDir();
        var bankKeys = Options.BankJwks();
        var fromSeq = Options.NotNegative("--from-seq", "The first sequence number to check.");
        var quorum = Options.Quorum();
        var local = new LocalPolicyOptions();
        var command = new Command("log", "Walks the file log and checks every entry, statement and checkpoint.")
        {
            programId, publicDir, bankKeys, fromSeq, quorum, local.Floor, local.Items,
        };
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, parse, async o =>
        {
            using var http = PublicSource.CreateClient();
            var id = parse.GetRequiredValue(programId);
            var verifier = new LogVerifier(PublicSource.OpenProgram(parse.GetRequiredValue(publicDir), id, http))
            {
                BankKeys = await Options.ReadKeysAsync(parse, bankKeys, http, cancel).ConfigureAwait(false),
            };
            var report = await verifier.VerifyAsync(id, parse.GetValue(fromSeq), parse.GetValue(quorum), null, local.Settings(parse, context), cancel).ConfigureAwait(false);
            return o.Report(report);
        }));
        return command;
    }

    private static Command Onchain(CliContext context)
    {
        var programId = Options.Required("--program", "The program id.");
        var publicDir = Options.PublicDir();
        var bankKeys = Options.BankJwks();
        var registry = Options.Registry();
        var rpc = Options.Rpc();
        var fromSeq = Options.NotNegative("--from-seq", "The first sequence number to check.");
        var command = new Command("onchain", "Checks every posted statement against the published files, and reports gaps and finality.")
        {
            programId, publicDir, bankKeys, registry, rpc, fromSeq,
        };
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, parse, async o =>
        {
            var client = await ChainOptions.OpenAsync(parse.GetRequiredValue(rpc), parse.GetRequiredValue(registry), cancel).ConfigureAwait(false);
            using var http = PublicSource.CreateClient();
            var id = parse.GetRequiredValue(programId);
            var verifier = new OnchainVerifier(PublicSource.OpenProgram(parse.GetRequiredValue(publicDir), id, http), client)
            {
                BankKeys = await Options.ReadKeysAsync(parse, bankKeys, http, cancel).ConfigureAwait(false),
            };
            var report = await verifier.VerifyAsync(id, parse.GetValue(fromSeq), context.Clock.GetUtcNow(), cancel).ConfigureAwait(false);
            return o.Report(report);
        }));
        return command;
    }
}
