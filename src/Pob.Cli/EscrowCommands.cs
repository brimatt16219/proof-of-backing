using System.CommandLine;
using System.Globalization;
using Pob.Chain;
using Pob.Core.Compact;
using Pob.Core.Escrow;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Onchain;
using Pob.Publisher;
using Pob.Verifier;

namespace Pob.Cli;

/// <summary><c>pob escrow</c>: recovers a ledger from escrow.</summary>
internal static class EscrowCommands
{
    /// <summary>The recovered ledger. It is private.</summary>
    public const string LedgerFile = "ledger.csv";

    /// <summary>The report of the recovery check.</summary>
    public const string ReportFile = "report.json";

    public static Command Build(CliContext context) => new("escrow", "Recovers a ledger from escrow.")
    {
        Open(context),
    };

    private static Command Open(CliContext context)
    {
        var bundle = Options.Required("--bundle", "The escrow bundle file.");
        var key = Options.Required("--key", "The escrow agent's private key PEM file.");
        var publicDir = Options.PublicDir();
        var output = Options.Required("--out", "The private folder for the recovered ledger and the report.");
        var rpc = new Option<string?>("--rpc") { Description = "The chain endpoint. With it, the statement is also compared with the registry." };
        var registry = new Option<string?>("--registry") { Description = "The registry contract address, used with --rpc." };
        var command = new Command("open", "Decrypts a bundle, proves that it matches the published statement and restores the balances.")
        {
            bundle, key, publicDir, output, rpc, registry,
        };
        command.Validators.Add(result =>
        {
            if (result.GetValue(rpc) is null != result.GetValue(registry) is null)
            {
                result.AddError("--rpc and --registry must be used together.");
            }
        });
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, async () =>
        {
            var ledgerPath = Path.Combine(parse.GetRequiredValue(output), LedgerFile);
            var reportPath = Path.Combine(parse.GetRequiredValue(output), ReportFile);
            SafeFiles.RequireNew([ledgerPath, reportPath]);

            var escrow = EscrowBundle.Parse(await File.ReadAllBytesAsync(parse.GetRequiredValue(bundle), cancel).ConfigureAwait(false));
            using var recipient = PemFileKeyStore.OpenEcdh(parse.GetRequiredValue(key));
            using var http = PublicSource.CreateClient();
            var files = PublicSource.OpenProgram(parse.GetRequiredValue(publicDir), escrow.Header.ProgramId, http);
            var reader = await OpenRegistryAsync(parse.GetValue(rpc), parse.GetValue(registry), cancel).ConfigureAwait(false);

            var recovery = await new EscrowVerifier(files, new PipeEscrowFormat(), reader)
                .OpenAsync(escrow, recipient, context.Clock.GetUtcNow(), cancel).ConfigureAwait(false);
            var exit = VerifyCommands.Write(context.Output, recovery.Report);
            if (recovery.Ledger is not { } ledger)
            {
                context.Error.WriteLine("The ledger was not written, because a check failed.");
                return exit;
            }
            SafeFiles.Create(ledgerPath, LedgerCsv.Format(ledger), ownerOnly: true);
            SafeFiles.Create(reportPath, recovery.Report.ToCanonicalJson(), ownerOnly: true);
            context.Output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Restored {ledger.Count} balances to {ledgerPath}"));
            return exit;
        }));
        return command;
    }

    private static async Task<IRegistryReader?> OpenRegistryAsync(string? rpc, string? registry, CancellationToken cancel)
    {
        if (rpc is null || registry is null)
        {
            return null;
        }
        var connection = await ChainConnection.ReadOnlyAsync(Options.RpcUri(rpc), cancel).ConfigureAwait(false);
        return await RegistryClient.OpenAsync(connection, ChainAddress.Parse(registry), cancel).ConfigureAwait(false);
    }
}
