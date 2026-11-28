using Pob.Core;

var builder = WebApplication.CreateSlimBuilder(args);
var app = builder.Build();
app.MapGet("/", () => Results.Text($"Pob.DemoApp ({ProtocolVersion.Current})"));
await app.RunAsync().ConfigureAwait(false);
