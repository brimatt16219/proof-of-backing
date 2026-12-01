using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Pob.Core.Crypto;
using Pob.Core.Keys;

namespace Pob.Cli.Demo;

/// <summary>A small seeded generator (SplitMix64), so that every run gives the same ledgers and secrets. Not for real use.</summary>
internal sealed class DemoRandom(ulong seed) : IEntropySource
{
    private ulong _state = seed;

    public ulong Next()
    {
        _state += 0x9E3779B97F4A7C15;
        var z = _state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }

    /// <summary>A number from 0 to below the limit.</summary>
    public int Next(int limit) => (int)(Next() % (ulong)limit);

    public void Fill(Span<byte> destination)
    {
        Span<byte> word = stackalloc byte[8];
        for (var i = 0; i < destination.Length; i++)
        {
            if (i % 8 == 0)
            {
                BinaryPrimitives.WriteUInt64BigEndian(word, Next());
            }
            destination[i] = word[i % 8];
        }
    }
}

/// <summary>A clock that the scenario sets.</summary>
internal sealed class DemoClock : TimeProvider
{
    public DateTimeOffset Now { get; set; }

    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
}

/// <summary>Keys that follow from the seed. Anyone can compute them, so they are for demos only.</summary>
internal static class DemoKeys
{
    private static readonly BigInteger Order = BigInteger.Parse(
        "0ffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551", NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

    public static EcdsaSigner Signer(ulong seed, string name) => new(ECDsa.Create(Parameters(seed, name)));

    public static ECDiffieHellman Escrow(ulong seed) => ECDiffieHellman.Create(Parameters(seed, "escrow"));

    private static ECParameters Parameters(ulong seed, string name)
    {
        var bytes = CryptoPrimitives.HkdfSha256(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"pob demo {seed}")), [], Encoding.UTF8.GetBytes(name), 48);
        var d = (new BigInteger(bytes, isUnsigned: true, isBigEndian: true) % (Order - 1)) + 1;
        var text = d.ToByteArray(isUnsigned: true, isBigEndian: true);
        var scalar = new byte[32];
        text.CopyTo(scalar, 32 - text.Length);
        // The public point is computed from the private number when it is left out.
        return new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = scalar };
    }
}
