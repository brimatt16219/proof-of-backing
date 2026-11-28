using Pob.Core.Crypto;

namespace Pob.Core.Compact;

/// <summary>
/// The daily statement fields covered by the compact signature (spec section 6).
/// </summary>
public sealed record CompactStatement
{
    /// <summary>The program id.</summary>
    public required string ProgramId { get; init; }

    /// <summary>The log sequence number.</summary>
    public required ulong Seq { get; init; }

    /// <summary>The cutoff in Unix seconds.</summary>
    public required ulong AsOfUnix { get; init; }

    /// <summary>The Merkle sum tree root hash, 32 bytes.</summary>
    public required ReadOnlyMemory<byte> RootHash { get; init; }

    /// <summary>The Merkle sum tree root sum.</summary>
    public required Amount RootSum { get; init; }

    /// <summary>The padded number of leaves.</summary>
    public required ulong TreeSize { get; init; }

    /// <summary>The sum of bank-attested balances.</summary>
    public required Amount AttestedCash { get; init; }

    /// <summary>The sum of reconciling items that add to cash.</summary>
    public required Amount AddsTotal { get; init; }

    /// <summary>The sum of reconciling items that subtract from cash.</summary>
    public required Amount SubtractsTotal { get; init; }

    /// <summary>The sum of overdrawn balances, as a positive amount.</summary>
    public required Amount Receivables { get; init; }

    /// <summary>The reconciliation status.</summary>
    public required StatementStatus Status { get; init; }

    /// <summary>The previous statement's digest, or 32 zero bytes for the first statement.</summary>
    public required ReadOnlyMemory<byte> PreviousDigest { get; init; }

    /// <summary>The exact bytes that are hashed and signed.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.CompactFormat"/> for a wrong hash length or status.</exception>
    public byte[] Preimage()
    {
        if (RootHash.Length != 32 || PreviousDigest.Length != 32)
        {
            throw new PobException(ErrorCodes.CompactFormat, "Root hash and previous digest must be 32 bytes.");
        }
        if (Status is not (StatementStatus.Pass or StatementStatus.Warn or StatementStatus.Fail))
        {
            throw new PobException(ErrorCodes.CompactFormat, "Status must be PASS, WARN or FAIL.");
        }
        return new TaggedInput(DomainTags.Statement)
            .Append(CompactKeys.ForProgram(ProgramId))
            .AppendU64(Seq)
            .AppendU64(AsOfUnix)
            .Append(RootHash.Span)
            .AppendU64(RootSum)
            .AppendU64(TreeSize)
            .AppendU64(AttestedCash)
            .AppendU64(AddsTotal)
            .AppendU64(SubtractsTotal)
            .AppendU64(Receivables)
            .Append([(byte)Status])
            .Append(PreviousDigest.Span)
            .ToArray();
    }

    /// <summary>The statement digest.</summary>
    public byte[] Digest() => CryptoPrimitives.Sha256(Preimage());
}
