using Fido2NetLib;
using Pob.Core;
using Pob.Core.Crypto;

namespace Pob.DemoApp;

/// <summary>A passkey registration that was started.</summary>
/// <param name="Options">The options the browser got.</param>
/// <param name="CustomerRef">The customer.</param>
/// <param name="Code">The enrollment code.</param>
public sealed record PendingRegistration(CredentialCreateOptions Options, string CustomerRef, string Code);

/// <summary>What the server remembers about one browser.</summary>
public sealed record Session
{
    /// <summary>The signed-in customer, or null.</summary>
    public string? CustomerRef { get; init; }

    /// <summary>A started registration, or null.</summary>
    public PendingRegistration? Registration { get; init; }

    /// <summary>A started sign-in, or null.</summary>
    public AssertionOptions? SignIn { get; init; }

    /// <summary>When the session ends.</summary>
    public required DateTimeOffset Expires { get; init; }
}

/// <summary>Sessions in memory. A restart signs everyone out.</summary>
public sealed class SessionStore(TimeProvider clock, IEntropySource entropy)
{
    /// <summary>The most sessions kept at once.</summary>
    public const int MaxSessions = 10_000;

    /// <summary>How long a started registration or sign-in can be finished.</summary>
    public static readonly TimeSpan CeremonyLifetime = TimeSpan.FromMinutes(5);

    /// <summary>How long a customer stays signed in.</summary>
    public static readonly TimeSpan SignedInLifetime = TimeSpan.FromMinutes(15);

    private const int TokenSize = 32;

    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    /// <summary>Starts a session with a new random token.</summary>
    /// <returns>The token, or null when there are too many sessions.</returns>
    public string? Start(TimeSpan lifetime, Func<Session, Session> fill)
    {
        ArgumentNullException.ThrowIfNull(fill);
        var bytes = new byte[TokenSize];
        entropy.Fill(bytes);
        var token = Base64UrlStrict.Encode(bytes);
        var now = clock.GetUtcNow();
        lock (_lock)
        {
            if (_sessions.Count >= MaxSessions)
            {
                foreach (var expired in _sessions.Where(s => s.Value.Expires <= now).Select(s => s.Key).ToArray())
                {
                    _sessions.Remove(expired);
                }
                if (_sessions.Count >= MaxSessions)
                {
                    return null;
                }
            }
            _sessions[token] = fill(new Session { Expires = now + lifetime });
            return token;
        }
    }

    /// <summary>Reads a session that has not ended.</summary>
    public Session? Find(string? token)
    {
        lock (_lock)
        {
            return token is not null && _sessions.TryGetValue(token, out var session) && session.Expires > clock.GetUtcNow() ? session : null;
        }
    }

    /// <summary>Reads and ends a session, so that a challenge can be answered only once.</summary>
    public Session? Take(string? token)
    {
        lock (_lock)
        {
            var session = Find(token);
            if (token is not null)
            {
                _sessions.Remove(token);
            }
            return session;
        }
    }
}
