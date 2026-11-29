using Pob.Core.Files;

namespace Pob.Cli;

/// <summary>A file path or an http address given on the command line.</summary>
internal static class FileOrUrl
{
    /// <summary>Reads the file or address.</summary>
    public static async Task<byte[]> ReadAsync(string location, HttpClient http, CancellationToken cancellationToken) =>
        Http(location) is { } uri
            ? await new HttpPublicSource(new Uri(uri, "."), http).ReadAsync(Uri.UnescapeDataString(uri.Segments[^1]), cancellationToken).ConfigureAwait(false)
            : await File.ReadAllBytesAsync(location, cancellationToken).ConfigureAwait(false);

    /// <summary>Names a file of the program a statement belongs to, from the public layout: <c>statements/{seq}.jws</c>.</summary>
    public static string FromStatement(string statement, string publicPath) =>
        Http(statement) is { } uri
            ? new Uri(uri, $"../{publicPath}").AbsoluteUri
            : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(statement))!, "..", publicPath);

    private static Uri? Http(string location) =>
        Uri.TryCreate(location, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;
}
