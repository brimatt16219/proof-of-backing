using System.Security.Cryptography;

namespace Pob.Core.Crypto;

/// <summary>Supplies random bytes, so that tests and demos can be repeatable.</summary>
public interface IEntropySource
{
    /// <summary>Fills the buffer with random bytes.</summary>
    void Fill(Span<byte> destination);
}

/// <summary>The operating system's cryptographic random source.</summary>
public sealed class SystemEntropySource : IEntropySource
{
    /// <inheritdoc />
    public void Fill(Span<byte> destination) => RandomNumberGenerator.Fill(destination);
}
