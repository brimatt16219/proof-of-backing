using System.Globalization;
using Pob.Core;
using Pob.Core.Crypto;
using Pob.DemoApp;

const int usage = 64;
try
{
    switch (args)
    {
        case ["enroll", "--config", var config, "--customer-ref", var customerRef]:
            Console.WriteLine(CustomerStore.Open(DemoConfig.Load(config).CustomersFile, new SystemEntropySource()).Enroll(customerRef));
            return 0;
        case ["serve", "--config", var config, "--port", var text]
            when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535:
            var app = DemoServer.Build(DemoConfig.Load(config), port, TimeProvider.System, new SystemEntropySource());
            await using (app.ConfigureAwait(false))
            {
                await app.StartAsync().ConfigureAwait(false);
                Console.WriteLine($"Open {DemoServer.Origin(port)}");
                await app.WaitForShutdownAsync().ConfigureAwait(false);
            }
            return 0;
        default:
            Console.Error.WriteLine("Usage: Pob.DemoApp serve --config <file> --port <n>");
            Console.Error.WriteLine("       Pob.DemoApp enroll --config <file> --customer-ref <ref>   (while the app is stopped)");
            return usage;
    }
}
catch (PobException ex)
{
    Console.Error.WriteLine($"error {ex.Code}: {ex.Message}");
    return 3;
}
catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
{
    Console.Error.WriteLine($"error usage: {ex.Message}");
    return usage;
}
