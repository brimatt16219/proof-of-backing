using Pob.Core;
using Pob.Core.Attestations;
using Pob.Core.Formats;

namespace Pob.Publisher;

/// <summary>Reads bank attestations from a folder of <c>.jws</c> files or from the bank's API.</summary>
public static class AttestationSource
{
    private const int MaxResponseBytes = 1 << 20;

    /// <summary>Loads attestations. An http or https address is fetched; anything else is a folder.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.PublishInput"/> when there are none or the bank refuses.</exception>
    public static async Task<IReadOnlyList<string>> LoadAsync(string source, string programId, Timestamp asOf, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asOf);
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return await FetchAsync(uri, programId, asOf, cancellationToken).ConfigureAwait(false);
        }
        if (!Directory.Exists(source))
        {
            throw new PobException(ErrorCodes.PublishInput, $"The attestations folder {source} does not exist.");
        }
        string[] files = [.. Directory.GetFiles(source, "*.jws").Order(StringComparer.Ordinal)];
        return files.Length > 0
            ? [.. files.Select(f => File.ReadAllText(f).Trim())]
            : throw new PobException(ErrorCodes.PublishInput, $"The attestations folder {source} has no .jws files.");
    }

    private static async Task<IReadOnlyList<string>> FetchAsync(Uri bank, string programId, Timestamp asOf, CancellationToken cancellationToken)
    {
        // Redirects are off so that only the address the user named is contacted.
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { MaxResponseContentBufferSize = MaxResponseBytes };
        var address = $"{bank.AbsoluteUri.TrimEnd('/')}/pob/v1/programs/{Uri.EscapeDataString(programId)}/attestations?as_of={Uri.EscapeDataString(asOf.Text)}";
        try
        {
            using var response = await client.GetAsync(new Uri(address), cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new PobException(ErrorCodes.PublishInput, $"The bank answered with HTTP {(int)response.StatusCode}.");
            }
            return AttestationResponse.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new PobException(ErrorCodes.PublishInput, $"The bank could not be reached: {ex.Message}", ex);
        }
    }
}
