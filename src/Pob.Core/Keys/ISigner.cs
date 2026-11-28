namespace Pob.Core.Keys;

/// <summary>
/// Produces ES256 signatures without exposing the private key (spec section 8, "Data protection rules").
/// </summary>
public interface ISigner : IDisposable
{
    /// <summary>The public key, with <c>kid</c> set to its thumbprint.</summary>
    Jwk PublicKey { get; }

    /// <summary>Signs data with ECDSA P-256 and SHA-256, returning the 64-byte IEEE P1363 signature (r || s).</summary>
    byte[] Sign(ReadOnlySpan<byte> data);
}

/// <summary>
/// Opens signers by reference. The reference implementation reads PEM files; an HSM-backed store is future work.
/// </summary>
public interface IKeyStore
{
    /// <summary>Opens the signer named by <paramref name="reference"/>.</summary>
    ISigner OpenSigner(string reference);
}
