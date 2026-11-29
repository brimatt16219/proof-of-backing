using System.CommandLine;
using Pob.Core.Compact;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Reconciliation;
using Pob.Publisher;

namespace Pob.Cli;

/// <summary><c>pob publish</c>: runs the daily cycle for one program and day.</summary>
internal static class PublishCommand
{
    public static Command Build(CliContext context)
    {
        var program = Options.Required("--program", "Program configuration file.");
        var ledger = Options.Required("--ledger", "Ledger snapshot CSV.");
        var asOf = Options.Required("--as-of", "Cutoff as an RFC 3339 timestamp with an offset.");
        var attestations = Options.Required("--attestations", "Folder of .jws files, or the bank's base URL.");
        var publicOut = Options.Required("--public-out", "Public output folder.");
        var proofsOut = Options.Required("--proofs-out", "Private output folder for customer proofs.");
        var escrowOut = Options.Required("--escrow-out", "Private output folder for escrow bundles.");
        var reconciling = new Option<string?>("--reconciling") { Description = "Reconciling items file." };

        var command = new Command("publish", "Runs the full daily cycle for one program and day. Never overwrites a published day.")
        {
            program, ledger, asOf, attestations, publicOut, proofsOut, escrowOut, reconciling,
        };
        command.SetAction((parse, cancellationToken) => CommandRunner.RunAsync(context, parse, async o =>
        {
            using var loaded = LoadedProgram.Load(parse.GetRequiredValue(program), new PemFileKeyStore());
            var cutoff = Timestamp.Parse(parse.GetRequiredValue(asOf));
            var itemsPath = parse.GetValue(reconciling);
            var request = new PublishRequest
            {
                Program = loaded,
                AsOf = cutoff,
                Ledger = LedgerCsv.Parse(await File.ReadAllBytesAsync(parse.GetRequiredValue(ledger), cancellationToken).ConfigureAwait(false)),
                Attestations = await AttestationSource.LoadAsync(parse.GetRequiredValue(attestations), loaded.Public.ProgramId, cutoff, cancellationToken).ConfigureAwait(false),
                Reconciling = itemsPath is null ? null : ReconcilingItemsFile.Parse(await File.ReadAllBytesAsync(itemsPath, cancellationToken).ConfigureAwait(false)),
                Folders = new PublishFolders(parse.GetRequiredValue(publicOut), parse.GetRequiredValue(proofsOut), parse.GetRequiredValue(escrowOut)),
            };
            var day = new DayPublisher(context.Clock, context.Entropy).Publish(request);
            return Report(o, day);
        }));
        return command;
    }

    private static int Report(CommandOutput o, BuiltDay day)
    {
        var r = day.Statement.Reconciliation;
        o.Line($"Published {day.Statement.ProgramId} day {day.Entry.Seq} as of {day.Statement.AsOf}");
        o.Set("program_id", day.Statement.ProgramId);
        o.Set("seq", day.Entry.Seq);
        o.Set("as_of", day.Statement.AsOf.Text);
        o.Field("statement_id", "Statement:     ", day.StatementId);
        o.Field("liabilities", "Liabilities:   ", r.Liabilities.ToString());
        o.Field("adjusted_cash", "Adjusted cash: ", r.AdjustedCash.ToString());
        o.Field("shortfall", "Shortfall:     ", Reconciler.Shortfall(r).ToString());
        o.Field("coverage_bps", "Coverage bps:  ", r.CoverageBps);
        o.Status("Status:        ", r.Status.ToString().ToUpperInvariant());
        return r.Status switch
        {
            StatementStatus.Pass => ExitCodes.Pass,
            StatementStatus.Warn => ExitCodes.Warn,
            StatementStatus.Fail => ExitCodes.Fail,
            _ => ExitCodes.Internal,
        };
    }
}
