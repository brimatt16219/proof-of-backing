using System.Security.Cryptography;
using Pob.Core.Keys;

namespace Pob.Cli.Vectors;

/// <summary>
/// The fixed keys of the test vectors. They are public on purpose and must never be used for anything else.
/// </summary>
/// <remarks>File modes are not checked, because Git does not keep them.</remarks>
internal sealed class VectorKeys : IDisposable
{
    private const string Folder = "keys";

    private VectorKeys(string root)
    {
        Fintech = Signer(root, "fintech");
        Bank = Signer(root, "bank");
        Witness = Signer(root, "witness");
        Stranger = Signer(root, "stranger");
        Escrow = ECDiffieHellman.Create();
        Escrow.ImportFromPem(File.ReadAllText(PathOf(root, "escrow")));
    }

    public EcdsaSigner Fintech { get; }

    public EcdsaSigner Bank { get; }

    public EcdsaSigner Witness { get; }

    /// <summary>A key that no set lists.</summary>
    public EcdsaSigner Stranger { get; }

    public ECDiffieHellman Escrow { get; }

    public Jwk EscrowJwk => Jwk.FromParameters(Escrow.ExportParameters(includePrivateParameters: false));

    /// <summary>Opens the keys in a vectors folder.</summary>
    public static VectorKeys Open(string root) => new(root);

    /// <summary>Opens the keys, and creates the ones that do not exist.</summary>
    public static VectorKeys OpenOrCreate(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, Folder));
        foreach (var name in new[] { "fintech", "bank", "witness", "stranger", "escrow" })
        {
            if (!File.Exists(PathOf(root, name)))
            {
                using var key = EcdsaSigner.Generate();
                key.WritePrivatePem(PathOf(root, name));
            }
        }
        return new VectorKeys(root);
    }

    public void Dispose()
    {
        Fintech.Dispose();
        Bank.Dispose();
        Witness.Dispose();
        Stranger.Dispose();
        Escrow.Dispose();
    }

    private static string PathOf(string root, string name) => Path.Combine(root, Folder, $"{name}.private.pem");

    private static EcdsaSigner Signer(string root, string name)
    {
        var key = ECDsa.Create();
        key.ImportFromPem(File.ReadAllText(PathOf(root, name)));
        return new EcdsaSigner(key);
    }
}
