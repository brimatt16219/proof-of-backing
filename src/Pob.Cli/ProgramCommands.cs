using System.CommandLine;
using System.Text;
using System.Text.Json;
using Pob.Core.Formats;
using Pob.Core.Tree;
using Pob.Publisher;

namespace Pob.Cli;

/// <summary><c>pob program</c>: program configuration.</summary>
internal static class ProgramCommands
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\n" };

    public static Command Build(CliContext context) => new("program", "Works with program configurations.")
    {
        Init(context),
    };

    private static Command Init(CliContext context)
    {
        var id = Options.Required("--id", "The program id.");
        var output = Options.Required("--out", "The configuration file to write.");
        var command = new Command("init", "Writes a program configuration template, and a notes file that explains each field.") { id, output };
        command.SetAction((parse, _) => CommandRunner.RunAsync(context, parse, o =>
        {
            var path = parse.GetRequiredValue(output);
            var notes = Path.ChangeExtension(path, ".notes.md");
            SafeFiles.RequireNew([path, notes]);
            var template = Template(parse.GetRequiredValue(id));
            // Strict parsing allows no comments in JSON, so the explanations are in their own file (ADR 0016).
            using var json = JsonDocument.Parse(template.ToCanonicalJson());
            SafeFiles.Create(path, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(json.RootElement, Indented) + "\n"));
            SafeFiles.Create(notes, Encoding.UTF8.GetBytes(Notes));
            o.Field("config_file", "Config: ", path);
            o.Field("notes_file", "Notes:  ", notes);
            return Task.FromResult(ExitCodes.Pass);
        }));
        return command;
    }

    /// <summary>A template that parses. Parsing it again checks the id.</summary>
    private static ProgramConfig Template(string id) => ProgramConfig.Parse(new ProgramConfig
    {
        ProgramId = id,
        FintechId = "acme-pay",
        FintechName = "Acme Pay",
        Currency = "USD",
        CutoffTimeZone = "America/New_York",
        MinTreeSize = MerkleSumTree.DefaultMinTreeSize,
        Bank = new ProgramBank("example-bank", "keys/bank.jwks.json", ["FBO-001"]),
        SigningKeyPath = "keys/fintech.private.pem",
        EscrowRecipientPath = "keys/escrow.public.jwk.json",
        Policy = Policy.Default,
    }.ToCanonicalJson());

    private static string Notes => """
        # Program configuration notes

        This file explains the configuration next to it. The configuration is private to the publisher. Relative paths start at its folder.

        | Field | Meaning |
        | --- | --- |
        | `v`, `typ` | The protocol version and the format. Do not change them. |
        | `program_id` | The program's stable public id. Never reuse an id for another program. |
        | `fintech_id`, `fintech_name` | The fintech's stable id and its public name. |
        | `currency` | One three-letter currency code for the whole program. |
        | `cutoff_time_zone` | The IANA time zone of the daily cutoff. |
        | `min_tree_size` | The smallest tree size. A larger value hides the number of customers better. |
        | `bank.bank_id` | The bank's id, exactly as in its attestations. |
        | `bank.jwks` | A copy of the bank's public keys. Get it from the bank's own address. |
        | `bank.fbo_accounts` | Every FBO account the program covers. Use the bank's opaque labels, never account numbers. |
        | `signing_key` | The fintech's private key. Create it with `pob keys generate --name fintech`. |
        | `escrow_recipient_jwk` | The escrow agent's public key. The agent creates it with `pob keys generate --name escrow --use escrow` and keeps the private part. |
        | `policy.warn_floor_bps` | Coverage below this is FAIL. 9990 means 99.90 percent. |
        | `policy.max_reconciling_bps` | Reconciling items above this share of liabilities are WARN. 50 means 0.50 percent. |
        | `witnesses` | Optional. A list of objects with `witness_id` and `jwks`. |

        The public part is published on the first day and can never change after that.

        """.ReplaceLineEndings("\n");
}
