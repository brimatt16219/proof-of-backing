using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Pob.Core.Crypto;

namespace Pob.Core.Tree;

/// <summary>
/// The hashes that make up the Merkle sum tree (spec section 3, "Leaves" and "Tree construction").
/// </summary>
public static class TreeHash
{
    /// <summary>The length of every hash and salt in bytes.</summary>
    public const int Size = 32;

    private static readonly byte[] NodePrefix = [.. Encoding.ASCII.GetBytes(DomainTags.Node), 0];

    /// <summary>The account commitment of a customer.</summary>
    public static byte[] Account(string programId, string customerRef) =>
        new TaggedInput(DomainTags.Account).AppendLp(programId).AppendLp(customerRef).Sha256();

    /// <summary>The customer's salt for one program and day.</summary>
    public static byte[] Salt(ReadOnlySpan<byte> dailySecret, TreeContext context, ReadOnlySpan<byte> account)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new TaggedInput(DomainTags.Salt).AppendLp(context.ProgramId).AppendLp(context.AsOf).Append(account).HmacSha256(dailySecret);
    }

    /// <summary>The hash of a customer leaf.</summary>
    public static byte[] CustomerLeaf(ReadOnlySpan<byte> salt, ReadOnlySpan<byte> account, Amount balance) =>
        new TaggedInput(DomainTags.Leaf).Append(salt).Append(account).AppendU64(balance).Sha256();

    /// <summary>The hash of the padding leaf with the given index, counted from 0.</summary>
    public static byte[] PaddingLeaf(ReadOnlySpan<byte> dailySecret, ulong index)
    {
        var mac = new TaggedInput(DomainTags.Pad).AppendU64(index).HmacSha256(dailySecret);
        return new TaggedInput(DomainTags.Pad).Append(mac).Sha256();
    }

    /// <summary>Writes the hash of an inner node, which covers both child hashes and both child sums.</summary>
    public static void Node(ReadOnlySpan<byte> leftHash, Amount leftSum, ReadOnlySpan<byte> rightHash, Amount rightSum, Span<byte> destination)
    {
        const int sumSize = 8;
        Span<byte> input = stackalloc byte[NodePrefix.Length + (2 * (Size + sumSize))];
        NodePrefix.CopyTo(input);
        var rest = input[NodePrefix.Length..];
        leftHash.CopyTo(rest);
        BinaryPrimitives.WriteUInt64BigEndian(rest[Size..], leftSum.Value);
        rest = rest[(Size + sumSize)..];
        rightHash.CopyTo(rest);
        BinaryPrimitives.WriteUInt64BigEndian(rest[Size..], rightSum.Value);
        SHA256.HashData(input, destination);
    }
}
