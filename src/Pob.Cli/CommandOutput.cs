using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Pob.Core.Json;
using Pob.Core.Reports;

namespace Pob.Cli;

/// <summary>
/// What one command prints. Text goes out line by line; with <c>--json</c> one canonical JSON object is printed at the end.
/// </summary>
internal sealed class CommandOutput
{
    private readonly CliContext _context;
    private readonly bool _json;
    private readonly bool _quiet;
    private readonly bool _color;
    private readonly JsonObject _result = [];

    public CommandOutput(CliContext context, ParseResult parse)
    {
        _context = context;
        _json = parse.GetValue(GlobalOptions.Json);
        _quiet = parse.GetValue(GlobalOptions.Quiet);
        _color = context.SetColor is not null && !parse.GetValue(GlobalOptions.NoColor) && string.IsNullOrEmpty(context.Environment("NO_COLOR"));
    }

    private bool ShowsText => !_json && !_quiet;

    /// <summary>Prints a line of text. JSON output leaves it out.</summary>
    public void Line(string text)
    {
        if (ShowsText)
        {
            _context.Output.WriteLine(text);
        }
    }

    /// <summary>Adds a value to JSON output only.</summary>
    public void Set(string name, JsonNode? value) => _result[name] = value;

    /// <summary>Prints a labelled value, and adds it to JSON output under <paramref name="name"/>.</summary>
    public void Field(string name, string label, string value)
    {
        Set(name, value);
        Line($"{label}{value}");
    }

    /// <summary>Prints a labelled number, and adds it to JSON output under <paramref name="name"/>.</summary>
    public void Field(string name, string label, long value)
    {
        Set(name, value);
        Line(label + value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Prints a remark, and adds it to the <c>notes</c> of JSON output.</summary>
    public void Note(string text)
    {
        if (_result["notes"] is not JsonArray notes)
        {
            notes = [];
            Set("notes", notes);
        }
        notes.Add(text);
        Line($"Note:    {text}");
    }

    /// <summary>Prints a status word in its color.</summary>
    public void Status(string label, string status)
    {
        Set("status", status);
        if (!ShowsText)
        {
            return;
        }
        _context.Output.Write(label);
        Colored(status, status);
        _context.Output.WriteLine();
    }

    /// <summary>Prints a report and returns its exit code.</summary>
    public int Report(VerificationReport report)
    {
        Set("report", JsonNode.Parse(report.ToCanonicalJson()));
        if (!ShowsText)
        {
            return (int)report.Status;
        }
        _context.Output.WriteLine($"Program: {report.ProgramId ?? "unknown"}");
        _context.Output.WriteLine($"As of:   {report.AsOf?.Text ?? "unknown"}");
        foreach (var check in report.Checks)
        {
            var name = check.Outcome == CheckOutcome.PendingOnchain ? "PENDING" : check.Outcome.ToString().ToUpperInvariant();
            Colored(name, $"{name,-8}");
            _context.Output.WriteLine(check.Detail.Length == 0 ? $" {check.Id}" : $" {check.Id}: {check.Detail}");
        }
        if (report.CoverageBpsUncapped is { } coverage)
        {
            _context.Output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Coverage: {coverage} bps"));
        }
        _context.Output.Write("Status:  ");
        var status = report.Status.ToString().ToUpperInvariant();
        Colored(status, status);
        _context.Output.WriteLine();
        return (int)report.Status;
    }

    /// <summary>Prints an error to the error stream, and adds it to JSON output.</summary>
    public void Error(string code, string message)
    {
        Set("error", new JsonObject { ["code"] = code, ["message"] = message });
        _context.Error.WriteLine($"error {code}: {message}");
    }

    /// <summary>Prints the JSON object so far, for a command that keeps running.</summary>
    public void Flush()
    {
        if (_json)
        {
            _context.Output.WriteLine(Encoding.UTF8.GetString(CanonicalJson.Serialize(_result)));
        }
        _context.Output.Flush();
    }

    /// <summary>Prints the JSON object if asked for.</summary>
    public int Finish(int exitCode)
    {
        if (_json)
        {
            Set("exit_code", exitCode);
            Flush();
        }
        return exitCode;
    }

    private void Colored(string status, string text)
    {
        ConsoleColor? color = status switch
        {
            "PASS" => ConsoleColor.Green,
            "WARN" or "PENDING" => ConsoleColor.Yellow,
            "FAIL" or "INVALID" => ConsoleColor.Red,
            _ => null,
        };
        if (!_color || color is null)
        {
            _context.Output.Write(text);
            return;
        }
        _context.SetColor!(color);
        _context.Output.Write(text);
        _context.SetColor!(null);
    }
}

/// <summary>Options every command takes.</summary>
internal static class GlobalOptions
{
    public static Option<bool> Json { get; } = new("--json") { Description = "Print one JSON object instead of text.", Recursive = true };

    public static Option<bool> Quiet { get; } = new("--quiet") { Description = "Print only errors. The exit code tells the result.", Recursive = true };

    public static Option<bool> NoColor { get; } = new("--no-color") { Description = "Print without colors. The NO_COLOR environment variable does the same.", Recursive = true };
}
