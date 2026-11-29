using System.CommandLine;
using System.Globalization;
using System.Text.Json.Nodes;
using Pob.Cli.Vectors;
using Pob.Core;

namespace Pob.Cli;

/// <summary><c>pob vectors</c>: the shared test vectors.</summary>
internal static class VectorsCommands
{
    private const string CasesFolder = "cases";

    public static Command Build(CliContext context) => new("vectors", "Creates and checks the shared test vectors.")
    {
        Generate(context),
        Check(context),
    };

    private static Command Generate(CliContext context)
    {
        var output = Options.Required("--out", "The vectors folder. Keys that are already there are used again.");
        var command = new Command("generate", "Creates every test vector. Never overwrites existing cases.") { output };
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, parse, async o =>
        {
            var root = parse.GetRequiredValue(output);
            var cases = Path.Combine(root, CasesFolder);
            if (Directory.Exists(cases))
            {
                throw new PobException(ErrorCodes.PublishExists, $"{cases} already exists. Existing files are never overwritten.");
            }
            using var keys = VectorKeys.OpenOrCreate(root);
            var count = 0;
            foreach (var vector in new VectorFactory(keys).All())
            {
                var expected = await VectorChecker.ExpectAsync(vector, cancel).ConfigureAwait(false);
                (vector with { Files = vector.Files.Concat(expected).ToDictionary(StringComparer.Ordinal) }).Save(Path.Combine(cases, vector.Name));
                count++;
            }
            o.Set("cases", count);
            o.Line(string.Create(CultureInfo.InvariantCulture, $"Created {count} test vectors in {cases}"));
            return ExitCodes.Pass;
        }));
        return command;
    }

    private static Command Check(CliContext context)
    {
        var folder = Options.Required("--dir", "The vectors folder.");
        var command = new Command("check", "Recomputes every deterministic value and verifies every signature.") { folder };
        command.SetAction((parse, cancel) => CommandRunner.RunAsync(context, parse, async o =>
        {
            var root = parse.GetRequiredValue(folder);
            using var keys = VectorKeys.Open(root);
            var checker = new VectorChecker(keys);
            var folders = Directory.GetDirectories(Path.Combine(root, CasesFolder));
            var problems = new JsonArray();
            foreach (var path in folders.Order(StringComparer.Ordinal))
            {
                var vector = VectorCase.Load(path);
                foreach (var problem in await checker.CheckAsync(vector, cancel).ConfigureAwait(false))
                {
                    problems.Add($"{vector.Name}: {problem}");
                    o.Line($"{vector.Name}: {problem}");
                }
            }
            if (folders.Length == 0)
            {
                throw new PobException(ErrorCodes.FormatSchema, $"{root} has no test vectors.");
            }
            o.Field("cases", "Cases:    ", folders.Length);
            o.Set("problems", problems);
            o.Line(string.Create(CultureInfo.InvariantCulture, $"Problems: {problems.Count}"));
            return problems.Count == 0 ? ExitCodes.Pass : ExitCodes.Invalid;
        }));
        return command;
    }
}
