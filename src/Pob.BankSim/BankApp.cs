using System.Globalization;
using Pob.Core;
using Pob.Core.Attestations;
using Pob.Core.Formats;

namespace Pob.BankSim;

/// <summary>
/// The simulator's HTTP routes (spec section 10). It listens on the loopback address only, because nothing is authenticated.
/// </summary>
public static class BankApp
{
    private const int MaxDelaySeconds = 60;
    private const int MaxWrongDays = 365;

    /// <summary>Builds the web application. Port 0 picks a free port.</summary>
    /// <param name="bank">The bank to serve.</param>
    /// <param name="port">The port.</param>
    /// <param name="clock">The clock used for injected delays.</param>
    /// <param name="onChanged">Called after a balance changes.</param>
    public static WebApplication Build(SimulatedBank bank, int port, TimeProvider clock, Action onChanged)
    {
        ArgumentNullException.ThrowIfNull(bank);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}"));
        var app = builder.Build();

        app.MapGet("/.well-known/pob/jwks.json", () => Json(bank.Keys.ToCanonicalJson()));
        app.MapGet("/pob/v1/programs/{programId}/attestations", async (string programId, HttpRequest request, CancellationToken cancellationToken) =>
        {
            if (!Timestamp.TryParse(request.Query["as_of"], out var asOf))
            {
                return Problem(400, "as_of must be an RFC 3339 timestamp with whole seconds and an offset.");
            }
            await Task.Delay(bank.Delay, clock, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<string> attestations;
            try
            {
                attestations = bank.Attest(programId, asOf);
            }
            catch (PobException ex) when (ex.Code == ErrorCodes.PublishTime)
            {
                return Problem(409, ex.Message);
            }
            return attestations.Count > 0 ? Json(AttestationResponse.Format(attestations)) : Problem(404, "Unknown program.");
        });
        MapAdmin(app, bank, onChanged);
        return app;
    }

    private static void MapAdmin(WebApplication app, SimulatedBank bank, Action onChanged)
    {
        app.MapPost("/admin/balance", (HttpRequest request) =>
        {
            if (!Amount.TryParse(request.Query["balance"], out var balance))
            {
                return Problem(400, "balance must be an amount string.");
            }
            if (!bank.SetBalance(request.Query["program_id"].ToString(), request.Query["fbo_account_id"].ToString(), balance))
            {
                return Problem(404, "Unknown account.");
            }
            onChanged();
            return Results.NoContent();
        });
        app.MapPost("/admin/delay", (HttpRequest request) =>
        {
            if (!TryInt(request, "seconds", 0, MaxDelaySeconds, out var seconds))
            {
                return Problem(400, "seconds must be from 0 to 60.");
            }
            bank.Delay = TimeSpan.FromSeconds(seconds);
            return Results.NoContent();
        });
        app.MapPost("/admin/wrong-date", (HttpRequest request) =>
        {
            if (!TryInt(request, "days", -MaxWrongDays, MaxWrongDays, out var days))
            {
                return Problem(400, "days must be from -365 to 365.");
            }
            bank.WrongDateDays = days;
            return Results.NoContent();
        });
    }

    private static bool TryInt(HttpRequest request, string name, int min, int max, out int value) =>
        int.TryParse(request.Query[name], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;

    private static IResult Json(byte[] content) => Results.Bytes(content, "application/json");

    private static IResult Problem(int status, string detail) => Results.Text(detail, statusCode: status);
}
