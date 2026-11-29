using System.CommandLine;
using System.Globalization;
using Pob.Core.Escrow;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Keys;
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
        var chain = new ChainOptions();
        var command = new Command("open", "Decrypts a bundle, proves that it matches the published statement and restores the balances.")
        {
            bundle, key, publicDir, output, chain.Rpc, chain.Registry,
        };
        chain.RequireBoth(command);
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, parse, async o =>
        {
            var ledgerPath = Path.Combine(parse.GetRequiredValue(output), LedgerFile);
            var reportPath = Path.Combine(parse.GetRequiredValue(output), ReportFile);
            SafeFiles.RequireNew([ledgerPath, reportPath]);

            var escrow = EscrowBundle.Parse(await File.ReadAllBytesAsync(parse.GetRequiredValue(bundle), cancel).ConfigureAwait(false));
            using var recipient = PemFileKeyStore.OpenEcdh(parse.GetRequiredValue(key));
            using var http = PublicSource.CreateClient();
            var files = PublicSource.OpenProgram(parse.GetRequiredValue(publicDir), escrow.Header.ProgramId, http);
            var reader = await chain.OpenAsync(parse, cancel).ConfigureAwait(false);

            var recovery = await new EscrowVerifier(files, new PipeEscrowFormat(), reader)
                .OpenAsync(escrow, recipient, context.Clock.GetUtcNow(), cancel).ConfigureAwait(false);
            var exit = o.Report(recovery.Report);
            if (recovery.Ledger is not { } ledger)
            {
                o.Note("The ledger was not written, because a check failed.");
                return exit;
            }
            SafeFiles.Create(ledgerPath, LedgerCsv.Format(ledger), ownerOnly: true);
            SafeFiles.Create(reportPath, recovery.Report.ToCanonicalJson(), ownerOnly: true);
            o.Line(string.Create(CultureInfo.InvariantCulture, $"Restored {ledger.Count} balances to {ledgerPath}"));
            o.Set("balances", ledger.Count);
            o.Set("ledger_file", ledgerPath);
            o.Set("report_file", reportPath);
            return exit;
        }));
        return command;
    }
}
