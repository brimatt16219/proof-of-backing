using Pob.Cli;

static void SetColor(ConsoleColor? color)
{
    if (color is { } value)
    {
        Console.ForegroundColor = value;
    }
    else
    {
        Console.ResetColor();
    }
}

return await PobApp.RunAsync(args, CliContext.Create(Console.Out, Console.Error, Console.IsOutputRedirected ? null : SetColor)).ConfigureAwait(false);
