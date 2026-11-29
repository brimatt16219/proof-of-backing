using System.Security.Cryptography;
using Pob.Core.Crypto;
using Pob.Core.Formats;
using Pob.Core.Keys;

namespace Pob.Core.Escrow;

/// <summary>
/// Encrypts and decrypts escrow bundles with ECDH P-256, HKDF-SHA-256 and AES-256-GCM (spec section 7).
/// </summary>
/// <remarks>Every bundle uses a new ephemeral key, salt and nonce, so equal inputs give different bundles.</remarks>
public static class EscrowCipher
{
    /// <summary>The largest plaintext. Its base64url text must fit in one JSON string of the platform's parser.</summary>
    public const int MaxPlaintextBytes = 120_000_000;

    private const int KeySize = 32;
    private const int TagSize = 16;
    private const int NonceSize = 12;

    private static ReadOnlySpan<byte> Info => "pob/0.1/escrow"u8;

    /// <summary>Encrypts a ledger for the escrow agent.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatJwk"/> when the recipient key is marked for signing.</exception>
    /// <exception cref="PobException">With <see cref="ErrorCodes.EscrowTooLarge"/> for a plaintext above <see cref="MaxPlaintextBytes"/>.</exception>
    public static EscrowBundle Seal(string programId, Timestamp asOf, string statementDigest, ReadOnlySpan<byte> plaintext, Jwk recipient)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        if (recipient.Alg is not null || recipient.Use is not null)
        {
            throw new PobException(ErrorCodes.FormatJwk, "The escrow recipient key must not be a signing key: leave out alg and use.");
        }
        if (plaintext.Length > MaxPlaintextBytes)
        {
            throw new PobException(ErrorCodes.EscrowTooLarge, $"The escrow plaintext is larger than {MaxPlaintextBytes} bytes.");
        }

        using var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var header = new EscrowHeader(programId, asOf, statementDigest, recipient.Thumbprint, Jwk.FromParameters(ephemeral.ExportParameters(includePrivateParameters: false)));
        var salt = RandomNumberGenerator.GetBytes(KeySize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];
        using var peer = recipient.ToEcdh();
        var key = DeriveKey(ephemeral, peer, salt);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, header.ToCanonicalJson());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
        return new EscrowBundle(header, salt, nonce, ciphertext, tag);
    }

    /// <summary>Decrypts a bundle. The caller should zero the result after use.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.EscrowDecrypt"/> for a wrong key or any change to the bundle.</exception>
    public static byte[] Open(EscrowBundle bundle, ECDiffieHellman recipientKey)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(recipientKey);
        if (Jwk.FromParameters(recipientKey.ExportParameters(includePrivateParameters: false)).Thumbprint != bundle.Header.RecipientKid)
        {
            throw new PobException(ErrorCodes.EscrowDecrypt, "The bundle is for another recipient key.");
        }

        var plaintext = new byte[bundle.Ciphertext.Length];
        using var peer = bundle.Header.Epk.ToEcdh();
        var key = DeriveKey(recipientKey, peer, bundle.HkdfSalt);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(bundle.Nonce, bundle.Ciphertext, bundle.Tag, plaintext, bundle.Header.ToCanonicalJson());
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new PobException(ErrorCodes.EscrowDecrypt, "The bundle was changed or the key is wrong.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
        return plaintext;
    }

    private static byte[] DeriveKey(ECDiffieHellman own, ECDiffieHellman peer, ReadOnlySpan<byte> salt)
    {
        using var peerPublic = peer.PublicKey;
        var secret = own.DeriveRawSecretAgreement(peerPublic);
        try
        {
            return CryptoPrimitives.HkdfSha256(secret, salt, Info, KeySize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }
}
