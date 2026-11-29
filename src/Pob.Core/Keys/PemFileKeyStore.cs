using System.Security.Cryptography;
using System.Text;

namespace Pob.Core.Keys;

/// <summary>
/// Opens P-256 private keys from PKCS#8 or SEC 1 PEM files. On Unix, files readable or writable by group or others are refused.
/// </summary>
public sealed class PemFileKeyStore : IKeyStore
{
    private const UnixFileMode GroupOrOther =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>True when a private key file mode grants any access to group or others.</summary>
    public static bool IsTooPermissive(UnixFileMode mode) => (mode & GroupOrOther) != 0;

    /// <inheritdoc />
    public ISigner OpenSigner(string reference)
    {
        var key = Open(reference, ECDsa.Create);
        try
        {
            return new EcdsaSigner(key);
        }
        catch (PobException)
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>Opens a P-256 key agreement key, such as an escrow agent's. The caller disposes it.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatKey"/>.</exception>
    public static ECDiffieHellman OpenEcdh(string path)
    {
        var key = Open(path, ECDiffieHellman.Create);
        if (key.ExportParameters(includePrivateParameters: false).Curve.Oid?.Value == EcdsaSigner.P256Oid)
        {
            return key;
        }
        key.Dispose();
        throw new PobException(ErrorCodes.FormatKey, "Only P-256 keys are supported.");
    }

    private static T Open<T>(string reference, Func<T> create)
        where T : ECAlgorithm
    {
        if (!File.Exists(reference))
        {
            throw new FileNotFoundException("Private key file not found.", reference);
        }
        if (!OperatingSystem.IsWindows() && IsTooPermissive(File.GetUnixFileMode(reference)))
        {
            throw new PobException(ErrorCodes.FormatKey, $"Private key file {reference} is readable by group or others; set mode 600.");
        }

        var bytes = File.ReadAllBytes(reference);
        var chars = Encoding.ASCII.GetChars(bytes);
        var key = create();
        try
        {
            key.ImportFromPem(chars);
            return key;
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            key.Dispose();
            throw new PobException(ErrorCodes.FormatKey, $"{reference} does not hold a P-256 private key in PEM form.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            Array.Clear(chars);
        }
    }
}
