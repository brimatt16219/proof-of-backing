using System.Net;

namespace Pob.Core.Files;

/// <summary>Reads public files from a folder or a web address.</summary>
public interface IPublicSource
{
    /// <summary>Reads a file, or returns null when it does not exist.</summary>
    Task<byte[]?> TryReadAsync(string relativePath, CancellationToken cancellationToken);
}

/// <summary>Opens and reads public sources.</summary>
public static class PublicSource
{
    /// <summary>The most bytes read from one file.</summary>
    public const int MaxFileBytes = 16 << 20;

    /// <summary>Opens the files of one program. An http or https address is fetched; anything else is a folder.</summary>
    public static IPublicSource OpenProgram(string root, string programId, HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(client);
        var folder = PublicPaths.ProgramFolder(programId);
        return Uri.TryCreate(root, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? new HttpPublicSource(new Uri($"{uri.AbsoluteUri.TrimEnd('/')}/{folder}/"), client)
            : new FolderPublicSource(Path.Combine(root, folder));
    }

    /// <summary>Creates a client that follows no redirects and reads at most <see cref="MaxFileBytes"/>.</summary>
    public static HttpClient CreateClient() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false }, disposeHandler: true) { MaxResponseContentBufferSize = MaxFileBytes };

    /// <summary>Reads a file that must exist.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.PublicFileMissing"/>.</exception>
    public static async Task<byte[]> ReadAsync(this IPublicSource source, string relativePath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        return await source.TryReadAsync(relativePath, cancellationToken).ConfigureAwait(false)
            ?? throw new PobException(ErrorCodes.PublicFileMissing, $"The public file {relativePath} is missing.");
    }
}

/// <summary>Public files in a folder.</summary>
public sealed class FolderPublicSource(string folder) : IPublicSource
{
    /// <inheritdoc />
    public async Task<byte[]?> TryReadAsync(string relativePath, CancellationToken cancellationToken)
    {
        var path = Path.Combine(folder, relativePath);
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false) : null;
    }
}

/// <summary>Public files on a static web host.</summary>
public sealed class HttpPublicSource(Uri folder, HttpClient client) : IPublicSource
{
    /// <inheritdoc />
    public async Task<byte[]?> TryReadAsync(string relativePath, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.GetAsync(new Uri(folder, relativePath), cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }
            if (!response.IsSuccessStatusCode)
            {
                throw new PobException(ErrorCodes.PublicFileMissing, $"The host answered with HTTP {(int)response.StatusCode} for {relativePath}.");
            }
            return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new PobException(ErrorCodes.PublicFileMissing, $"The host could not be read: {ex.Message}", ex);
        }
    }
}
