using Pob.Cli;

return await PobApp.RunAsync(args, CliContext.Create(Console.Out, Console.Error)).ConfigureAwait(false);
