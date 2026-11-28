using System.Security.Cryptography;
using System.Text;

namespace Pob.Core.Keys;

/// <summary>
/// An <see cref="ISigner"/> backed by an in-memory P-256 <see cref="ECDsa"/> key.
/// </summary>
public sealed class EcdsaSigner : ISigner
{
    /// <summary>The OID of the NIST P-256 curve.</summary>
    public const string P256Oid = "1.2.840.10045.3.1.7";

    private readonly ECDsa _key;

    /// <summary>Wraps a P-256 private key. The signer takes ownership of the key.</summary>
    public EcdsaSigner(ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.ExportParameters(includePrivateParameters: false).Curve.Oid?.Value != P256Oid)
        {
            throw new PobException(ErrorCodes.FormatKey, "Only P-256 keys are supported.");
        }
        _key = key;
        PublicKey = Jwk.FromECDsa(key);
    }

    /// <inheritdoc />
    public Jwk PublicKey { get; }

    /// <summary>Generates a fresh P-256 key pair.</summary>
    public static EcdsaSigner Generate() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    /// <inheritdoc />
    public byte[] Sign(ReadOnlySpan<byte> data) =>
        _key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    /// <summary>
    /// Writes the private key as a PKCS#8 PEM file. On Unix the file is created with mode 600.
    /// Refuses to overwrite an existing file.
    /// </summary>
    public void WritePrivatePem(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        var der = _key.ExportPkcs8PrivateKey();
        var pem = PemEncoding.Write("PRIVATE KEY", der);
        var utf8 = Encoding.ASCII.GetBytes(pem);
        try
        {
            using var stream = new FileStream(path, options);
            stream.Write(utf8);
            stream.Write("\n"u8);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(der);
            CryptographicOperations.ZeroMemory(utf8);
            Array.Clear(pem);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _key.Dispose();
}
