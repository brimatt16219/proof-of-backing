namespace Pob.Cli.Tests;

public class RootCommandTests
{
    [Fact]
    public async Task Help_exits_zero_and_names_the_protocol()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await PobApp.RunAsync(["--help"], CliContext.Create(output, error), TestContext.Current.CancellationToken);

        exit.ShouldBe(0);
        output.ToString().ShouldContain("pob/0.1");
    }
}
