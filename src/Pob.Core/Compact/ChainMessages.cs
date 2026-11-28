using System.Buffers.Binary;
using System.Text.RegularExpressions;
using Pob.Core.Crypto;
using Pob.Core.Formats;
using Pob.Core.Keys;

namespace Pob.Core.Compact;

/// <summary>A 20-byte contract or account address.</summary>
public sealed partial record ChainAddress
{
    private ChainAddress(string text) => Text = text;

    /// <summary>The address as 0x and 40 lowercase hex characters.</summary>
    public string Text { get; }

    /// <summary>Parses an address. Letter case is ignored.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatAddress"/>.</exception>
    public static ChainAddress Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Shape().IsMatch(text)
            ? new ChainAddress($"0x{text[2..].ToLowerInvariant()}")
            : throw new PobException(ErrorCodes.FormatAddress, "An address is 0x and 40 hex characters.");
    }

    /// <summary>The 20 bytes.</summary>
    public byte[] ToBytes() => Convert.FromHexString(Text.AsSpan(2));

    /// <inheritdoc />
    public override string ToString() => Text;

    [GeneratedRegex(@"\A0x[0-9a-fA-F]{40}\z")]
    private static partial Regex Shape();
}

/// <summary>What a bank signs to register its key (ADR 0010).</summary>
/// <param name="ChainId">The chain id.</param>
/// <param name="Directory">The bank directory contract.</param>
/// <param name="BankId">The bank id, 32 bytes.</param>
/// <param name="JwksUrlHash">SHA-256 of the bank's JWKS URL.</param>
public sealed record BankRegistrationMessage(ulong ChainId, ChainAddress Directory, ReadOnlyMemory<byte> BankId, ReadOnlyMemory<byte> JwksUrlHash)
{
    /// <summary>The bytes that are hashed and signed.</summary>
    public byte[] Preimage() => new TaggedInput(DomainTags.BankRegister)
        .Append(ChainMessages.U256(ChainId))
        .Append(Directory.ToBytes())
        .Append(BankId.Span)
        .Append(JwksUrlHash.Span)
        .ToArray();
}

/// <summary>What the fintech and the bank sign to create a program (ADR 0011).</summary>
/// <param name="ChainId">The chain id.</param>
/// <param name="Registry">The registry contract.</param>
/// <param name="Poster">The account that will post.</param>
/// <param name="ProgramId">The program id.</param>
/// <param name="FintechKey">The fintech key.</param>
/// <param name="BankId">The bank's onchain id, 32 bytes.</param>
/// <param name="Policy">The policy.</param>
/// <param name="FboAccounts">The FBO account labels.</param>
public sealed record ProgramRegistrationMessage(
    ulong ChainId,
    ChainAddress Registry,
    ChainAddress Poster,
    string ProgramId,
    Jwk FintechKey,
    ReadOnlyMemory<byte> BankId,
    Policy Policy,
    IReadOnlyList<string> FboAccounts)
{
    /// <summary>The bytes that are hashed and signed.</summary>
    public byte[] Preimage()
    {
        var input = new TaggedInput(DomainTags.ProgramRegister)
            .Append(ChainMessages.U256(ChainId))
            .Append(Registry.ToBytes())
            .Append(Poster.ToBytes())
            .Append(CompactKeys.ForProgram(ProgramId))
            .Append(Base64UrlStrict.Decode(FintechKey.X))
            .Append(Base64UrlStrict.Decode(FintechKey.Y))
            .Append(BankId.Span)
            .Append(U16(Policy.WarnFloorBps))
            .Append(U16(Policy.MaxReconcilingBps));
        foreach (var key in ChainMessages.SortedFboKeys(FboAccounts))
        {
            input.Append(key);
        }
        return input.ToArray();
    }

    private static byte[] U16(int value) => [(byte)(value >> 8), (byte)value];
}

/// <summary>Ids and encodings shared with the contracts.</summary>
public static class ChainMessages
{
    /// <summary>The onchain id of a bank whose first key is <paramref name="key"/>.</summary>
    public static byte[] BankId(Jwk key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return new TaggedInput(DomainTags.Bank).Append(Base64UrlStrict.Decode(key.X)).Append(Base64UrlStrict.Decode(key.Y)).Sha256();
    }

    /// <summary>The id of a program in a registry.</summary>
    public static byte[] RegistryId(string programId, Jwk fintechKey, ReadOnlySpan<byte> bankId)
    {
        ArgumentNullException.ThrowIfNull(fintechKey);
        return new TaggedInput(DomainTags.Program)
            .Append(CompactKeys.ForProgram(programId))
            .Append(Base64UrlStrict.Decode(fintechKey.X))
            .Append(Base64UrlStrict.Decode(fintechKey.Y))
            .Append(bankId)
            .Sha256();
    }

    /// <summary>The FBO keys in the ascending order the registry requires.</summary>
    public static IReadOnlyList<byte[]> SortedFboKeys(IEnumerable<string> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var keys = accounts.Select(CompactKeys.ForFboAccount).ToList();
        keys.Sort((a, b) => a.AsSpan().SequenceCompareTo(b));
        return keys;
    }

    internal static byte[] U256(ulong value)
    {
        var bytes = new byte[32];
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(24), value);
        return bytes;
    }
}
