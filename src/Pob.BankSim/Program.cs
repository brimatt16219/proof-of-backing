using System.Globalization;
using Pob.BankSim;
using Pob.Core.Crypto;
using Pob.Core.Keys;

if (args is not ["--state", var state, "--port", var portText] || !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port > 65535)
{
    Console.Error.WriteLine("Usage: Pob.BankSim --state <file> --port <n>");
    return 64;
}

using var bank = BankStateFile.Open(state, new PemFileKeyStore(), TimeProvider.System, new SystemEntropySource());
var app = BankApp.Build(bank, port, TimeProvider.System, () => BankStateFile.SaveBalances(state, bank));
await using (app.ConfigureAwait(false))
{
    await app.StartAsync().ConfigureAwait(false);
    Console.WriteLine($"Simulated bank {bank.BankId} listening on {string.Join(", ", app.Urls)}");
    await app.WaitForShutdownAsync().ConfigureAwait(false);
}
return 0;
