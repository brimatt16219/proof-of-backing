using System.CommandLine;
using System.Globalization;
using Pob.Core.Escrow;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Verifier;

namespace Pob.Cli;

/// <summary><c>pob audit</c>: auditor mode.</summary>
internal static class AuditCommand
{
    public static Command Build(CliContext context)
    {
        var bundle = Options.Required("--escrow", "The escrow bundle file.");
        var key = Options.Required("--key", "The escrow agent's private key PEM file.");
        var publicDir = Options.PublicDir();
        var bankKeys = Options.BankJwks();
        var chain = new ChainOptions();
        var local = new LocalPolicyOptions();
        var command = new Command("audit", "Auditor mode: checks the full ledger and the full statement of one day. Writes nothing.")
        {
            bundle, key, publicDir, bankKeys, chain.Rpc, chain.Registry, local.Floor, local.Items,
        };
        chain.RequireBoth(command);
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, async () =>
        {
            var escrow = EscrowBundle.Parse(await File.ReadAllBytesAsync(parse.GetRequiredValue(bundle), cancel).ConfigureAwait(false));
            using var recipient = PemFileKeyStore.OpenEcdh(parse.GetRequiredValue(key));
            using var http = PublicSource.CreateClient();
            var files = PublicSource.OpenProgram(parse.GetRequiredValue(publicDir), escrow.Header.ProgramId, http);
            var verifier = new EscrowVerifier(files, new PipeEscrowFormat(), await chain.OpenAsync(parse, cancel).ConfigureAwait(false))
            {
                BankKeys = await Options.ReadKeysAsync(parse, bankKeys, http, cancel).ConfigureAwait(false),
            };
            var audit = await verifier.AuditAsync(escrow, recipient, local.Settings(parse, context), cancel).ConfigureAwait(false);
            var exit = VerifyCommands.Write(context.Output, audit.Report);
            Describe(context.Output, audit);
            return exit;
        }));
        return command;
    }

    /// <summary>Prints totals and the items an auditor can ask evidence for. Never prints a customer.</summary>
    private static void Describe(TextWriter output, AuditResult audit)
    {
        if (audit.Customers is { } customers)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Customers:     {customers}"));
        }
        if (audit.Statement is not { } statement)
        {
            return;
        }
        var r = statement.Reconciliation;
        output.WriteLine($"Liabilities:   {r.Liabilities}");
        output.WriteLine($"Receivables:   {r.Receivables}");
        output.WriteLine($"Attested cash: {r.AttestedCash}");
        output.WriteLine($"Adjusted cash: {r.AdjustedCash}");
        foreach (var item in r.Items)
        {
            output.WriteLine($"Ask evidence:  {item.Kind} {(item.AddsToCash ? "+" : "-")}{item.Amount} {item.Note}");
        }
    }
}
