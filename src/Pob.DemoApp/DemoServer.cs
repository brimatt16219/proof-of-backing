using System.Globalization;
using System.Text.Json.Serialization;
using Fido2NetLib;
using Fido2NetLib.Objects;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Pob.Core.Crypto;
using Pob.Core.Files;
using Pob.Core.Formats;

namespace Pob.DemoApp;

/// <summary>A request to start a passkey registration.</summary>
/// <param name="Code">The one-time enrollment code.</param>
public sealed record RegistrationRequest([property: JsonPropertyName("code")] string? Code);

/// <summary>
/// The sample fintech app: passkey sign-in, the customer's own proof, and the page that verifies it in the browser.
/// It listens on this machine only. Browsers allow passkeys on localhost without https.
/// </summary>
public static class DemoServer
{
    /// <summary>The session cookie.</summary>
    public const string CookieName = "pob_session";

    private const long MaxRequestBytes = 64 * 1024;

    /// <summary>The address customers open.</summary>
    public static string Origin(int port) => string.Create(CultureInfo.InvariantCulture, $"http://localhost:{port}");

    /// <summary>Builds the web application.</summary>
    /// <param name="config">The configuration, with absolute paths.</param>
    /// <param name="port">The port.</param>
    /// <param name="clock">The clock for sessions.</param>
    /// <param name="entropy">Random bytes for tokens.</param>
    public static WebApplication Build(DemoConfig config, int port, TimeProvider clock, IEntropySource entropy)
    {
        ArgumentNullException.ThrowIfNull(config);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.ListenLocalhost(port);
            kestrel.Limits.MaxRequestBodySize = MaxRequestBytes;
            kestrel.AddServerHeader = false;
        });
        var app = builder.Build();
        var origin = Origin(port);
        var connect = string.Join(' ', new[] { "'self'", OriginOf(config.RpcUrl), OriginOf(config.BankJwksUrl) }.OfType<string>().Distinct());
        app.Use((context, next) => GuardAsync(context, next, origin, connect));

        var customers = CustomerStore.Open(config.CustomersFile, entropy);
        var sessions = new SessionStore(clock, entropy);
        var fido = new Fido2(new Fido2Configuration { RPID = "localhost", RPName = "Acme Pay demo", Origins = new HashSet<string> { origin } });
        MapPage(app, config);
        MapRegistration(app, fido, customers, sessions);
        MapSignIn(app, fido, customers, sessions);
        MapCustomer(app, new ProofFiles(config), sessions);
        return app;
    }

    /// <summary>Refuses other hosts and origins, and sets the security headers.</summary>
    private static Task GuardAsync(HttpContext context, RequestDelegate next, string origin, string connect)
    {
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy =
            $"default-src 'none'; script-src 'self'; style-src 'self'; connect-src {connect}; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        headers.CacheControl = "no-store";
        var request = context.Request;
        // Another host name would be DNS rebinding. Another origin on a post would be another site's page.
        var foreign = $"{request.Scheme}://{request.Host}" != origin || (!HttpMethods.IsGet(request.Method) && request.Headers.Origin != origin);
        if (foreign)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }
        return next(context);
    }

    private static void MapPage(WebApplication app, DemoConfig config)
    {
        Page("/", "index.html", "text/html; charset=utf-8");
        Page("/app.css", "app.css", "text/css; charset=utf-8");
        Page("/app.js", "app.js", "text/javascript; charset=utf-8");
        app.MapGet("/api/config", () => Results.Json(new Dictionary<string, string?>
        {
            ["program_id"] = config.ProgramId,
            ["rpc_url"] = config.RpcUrl,
            ["registry"] = config.Registry,
            ["bank_jwks_url"] = config.BankJwksUrl,
        }));

        var types = new FileExtensionContentTypeProvider { Mappings = { [".jws"] = "application/jose" } };
        app.UseStaticFiles(new StaticFileOptions
        {
            RequestPath = "/public",
            FileProvider = new PhysicalFileProvider(Directory.CreateDirectory(Path.Combine(config.PublicDir, PublicPaths.ProgramFolder(config.ProgramId))).FullName),
            ContentTypeProvider = types,
        });

        void Page(string route, string name, string type)
        {
            using var stream = typeof(DemoServer).Assembly.GetManifestResourceStream($"Pob.DemoApp.wwwroot.{name}")
                ?? throw new InvalidOperationException($"The page file {name} is missing.");
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var content = memory.ToArray();
            app.MapGet(route, () => Results.Bytes(content, type));
        }
    }

    private static void MapRegistration(WebApplication app, Fido2 fido, CustomerStore customers, SessionStore sessions)
    {
        app.MapPost("/api/register/options", (RegistrationRequest body, HttpContext context) =>
        {
            if (body.Code is null || customers.FindByCode(body.Code) is not { } customer)
            {
                return Problem(StatusCodes.Status403Forbidden, "The enrollment code is not valid.");
            }
            var options = fido.RequestNewCredential(new RequestNewCredentialParams
            {
                // Authenticators show the name. The customer reference stays private.
                User = new Fido2User { Id = customer.UserHandle, Name = "Acme Pay customer", DisplayName = "Acme Pay customer" },
                ExcludeCredentials = [.. customer.Passkeys.Select(p => new PublicKeyCredentialDescriptor(p.Id))],
                AuthenticatorSelection = new AuthenticatorSelection { ResidentKey = ResidentKeyRequirement.Required, UserVerification = UserVerificationRequirement.Required },
                AttestationPreference = AttestationConveyancePreference.None,
                // Only P-256, the same curve as the bank and fintech keys.
                PubKeyCredParams = [new PubKeyCredParam(COSE.Algorithm.ES256)],
            });
            return StartCeremony(context, sessions, s => s with { Registration = new PendingRegistration(options, customer.CustomerRef, body.Code) }, options.ToJson());
        });

        app.MapPost("/api/register/verify", async (AuthenticatorAttestationRawResponse response, HttpContext context, CancellationToken cancel) =>
        {
            if (sessions.Take(Token(context))?.Registration is not { } pending)
            {
                return Problem(StatusCodes.Status400BadRequest, "Start the registration again.");
            }
            try
            {
                var credential = await fido.MakeNewCredentialAsync(
                    new MakeNewCredentialParams
                    {
                        AttestationResponse = response,
                        OriginalOptions = pending.Options,
                        IsCredentialIdUniqueToUserCallback = (args, _) => Task.FromResult(customers.FindPasskey(args.CredentialId) is null),
                    },
                    cancel).ConfigureAwait(false);
                return customers.AddPasskey(pending.CustomerRef, pending.Code, new Passkey(credential.Id, credential.PublicKey, credential.SignCount))
                    ? SignIn(context, sessions, pending.CustomerRef)
                    : Problem(StatusCodes.Status403Forbidden, "The enrollment code is not valid.");
            }
            catch (Fido2VerificationException)
            {
                return Problem(StatusCodes.Status400BadRequest, "The passkey could not be verified.");
            }
        });
    }

    private static void MapSignIn(WebApplication app, Fido2 fido, CustomerStore customers, SessionStore sessions)
    {
        app.MapPost("/api/signin/options", (HttpContext context) =>
        {
            // No list of passkeys, so nobody learns which customers exist.
            var options = fido.GetAssertionOptions(new GetAssertionOptionsParams { UserVerification = UserVerificationRequirement.Required });
            return StartCeremony(context, sessions, s => s with { SignIn = options }, options.ToJson());
        });

        app.MapPost("/api/signin/verify", async (AuthenticatorAssertionRawResponse response, HttpContext context, CancellationToken cancel) =>
        {
            if (sessions.Take(Token(context))?.SignIn is not { } options)
            {
                return Problem(StatusCodes.Status400BadRequest, "Start the sign-in again.");
            }
            if (customers.FindPasskey(response.RawId) is not var (customer, passkey))
            {
                return Problem(StatusCodes.Status403Forbidden, "The passkey could not be verified.");
            }
            try
            {
                var result = await fido.MakeAssertionAsync(
                    new MakeAssertionParams
                    {
                        AssertionResponse = response,
                        OriginalOptions = options,
                        StoredPublicKey = passkey.PublicKey,
                        StoredSignatureCounter = passkey.SignCount,
                        IsUserHandleOwnerOfCredentialIdCallback = (args, _) => Task.FromResult(args.UserHandle.AsSpan().SequenceEqual(customer.UserHandle)),
                    },
                    cancel).ConfigureAwait(false);
                customers.UpdateCounter(passkey.Id, result.SignCount);
                return SignIn(context, sessions, customer.CustomerRef);
            }
            catch (Fido2VerificationException)
            {
                return Problem(StatusCodes.Status403Forbidden, "The passkey could not be verified.");
            }
        });

        app.MapPost("/api/signout", (HttpContext context) =>
        {
            sessions.Take(Token(context));
            context.Response.Cookies.Delete(CookieName);
            return Results.NoContent();
        });
    }

    private static void MapCustomer(WebApplication app, ProofFiles proofs, SessionStore sessions)
    {
        app.MapGet("/api/me", (HttpContext context) => sessions.Find(Token(context))?.CustomerRef is { } customer
            ? Results.Json(new Dictionary<string, string> { ["customer_ref"] = customer })
            : SignInFirst());

        app.MapGet("/pob/v1/me/proof", async (HttpContext context, CancellationToken cancel) =>
        {
            if (sessions.Find(Token(context))?.CustomerRef is not { } customer)
            {
                return SignInFirst();
            }
            var text = context.Request.Query["as_of"].ToString();
            Timestamp? asOf = null;
            if (text is not ("" or "latest") && !Timestamp.TryParse(text, out asOf))
            {
                return Problem(StatusCodes.Status400BadRequest, "as_of must be latest or an RFC 3339 timestamp with whole seconds and an offset.");
            }
            return await proofs.FindAsync(customer, asOf, cancel).ConfigureAwait(false) is { } proof
                ? Results.Bytes(proof, "application/json")
                : Problem(StatusCodes.Status404NotFound, "There is no proof for that cutoff.");
        });
    }

    private static IResult StartCeremony(HttpContext context, SessionStore sessions, Func<Session, Session> fill, string options)
    {
        sessions.Take(Token(context));
        return SetCookie(context, sessions.Start(SessionStore.CeremonyLifetime, fill))
            ? Results.Text(options, "application/json")
            : Problem(StatusCodes.Status503ServiceUnavailable, "There are too many sessions.");
    }

    /// <summary>Signs in with a new token, so that a token from before the sign-in is worth nothing.</summary>
    private static IResult SignIn(HttpContext context, SessionStore sessions, string customerRef) =>
        SetCookie(context, sessions.Start(SessionStore.SignedInLifetime, s => s with { CustomerRef = customerRef }))
            ? Results.NoContent()
            : Problem(StatusCodes.Status503ServiceUnavailable, "There are too many sessions.");

    private static bool SetCookie(HttpContext context, string? token)
    {
        if (token is not null)
        {
            context.Response.Cookies.Append(CookieName, token, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, IsEssential = true });
        }
        return token is not null;
    }

    private static string? Token(HttpContext context) => context.Request.Cookies[CookieName];

    private static string? OriginOf(string? url) => url is null ? null : new Uri(url).GetLeftPart(UriPartial.Authority);

    private static IResult SignInFirst() => Problem(StatusCodes.Status401Unauthorized, "Sign in first.");

    private static IResult Problem(int status, string message) => Results.Json(new Dictionary<string, string> { ["error"] = message }, statusCode: status);
}
