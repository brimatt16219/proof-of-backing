using Pob.Core;

var builder = WebApplication.CreateSlimBuilder(args);
var app = builder.Build();
app.MapGet("/", () => Results.Text($"Pob.BankSim ({ProtocolVersion.Current})"));
await app.RunAsync().ConfigureAwait(false);
