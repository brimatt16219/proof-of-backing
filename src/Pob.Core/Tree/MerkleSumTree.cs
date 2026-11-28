using System.Numerics;

namespace Pob.Core.Tree;

/// <summary>
/// The Merkle sum tree over one day's customer balances (spec section 3).
/// </summary>
/// <remarks>Holds private data (salts and balances) and must stay with the publisher or trustee.</remarks>
public sealed class MerkleSumTree
{
    /// <summary>The default smallest tree size.</summary>
    public const int DefaultMinTreeSize = 1024;

    /// <summary>The largest supported tree size, 2^24 leaves.</summary>
    public const int MaxTreeSize = 1 << 24;

    private readonly Level[] _levels;
    private readonly Dictionary<string, int> _positions;
    private readonly byte[][] _accounts;
    private readonly byte[][] _salts;
    private readonly Amount[] _balances;
    private readonly int[] _leafIndexes;

    private MerkleSumTree(Level[] levels, Dictionary<string, int> positions, byte[][] accounts, byte[][] salts, Amount[] balances, int[] leafIndexes, Amount receivables)
    {
        _levels = levels;
        _positions = positions;
        _accounts = accounts;
        _salts = salts;
        _balances = balances;
        _leafIndexes = leafIndexes;
        Receivables = receivables;
        Commitment = new TreeCommitment(levels[^1].Hash(0).ToArray(), levels[^1].Sums[0], levels[0].Sums.Length);
    }

    /// <summary>The root hash, total and size.</summary>
    public TreeCommitment Commitment { get; }

    /// <summary>The sum of overdrawn balances, as a positive amount.</summary>
    public Amount Receivables { get; }

    /// <summary>Builds the tree. The result does not depend on the order of the entries.</summary>
    /// <exception cref="PobException">For duplicate or empty customers, amounts out of range, or bad parameters.</exception>
    public static MerkleSumTree Build(TreeContext context, ReadOnlySpan<byte> dailySecret, IReadOnlyList<LedgerEntry> entries, int minTreeSize = DefaultMinTreeSize)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(entries);
        if (dailySecret.Length != TreeHash.Size)
        {
            throw new PobException(ErrorCodes.TreeFormat, "The daily secret must be 32 bytes.");
        }
        if (minTreeSize is < 1 or > MaxTreeSize || entries.Count > MaxTreeSize)
        {
            throw new PobException(ErrorCodes.TreeFormat, $"The tree size must be between 1 and {MaxTreeSize}.");
        }

        var count = entries.Count;
        var size = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(count, minTreeSize));
        var positions = new Dictionary<string, int>(count, StringComparer.Ordinal);
        var accounts = new byte[count][];
        var salts = new byte[count][];
        var balances = new Amount[count];
        var hashes = new byte[size][];
        var receivables = Amount.Zero;

        for (var i = 0; i < count; i++)
        {
            var entry = entries[i];
            if (string.IsNullOrEmpty(entry.CustomerRef))
            {
                throw new PobException(ErrorCodes.LedgerFormat, "customer_ref must not be empty.");
            }
            if (!positions.TryAdd(entry.CustomerRef, i))
            {
                throw new PobException(ErrorCodes.LedgerDuplicate, "A customer_ref appears more than once in the ledger.");
            }
            var magnitude = new Amount(entry.Balance < 0 ? unchecked((ulong)-entry.Balance) : (ulong)entry.Balance);
            if (entry.Balance < 0)
            {
                receivables += magnitude;
            }
            else
            {
                balances[i] = magnitude;
            }
            accounts[i] = TreeHash.Account(context.ProgramId, entry.CustomerRef);
            salts[i] = TreeHash.Salt(dailySecret, context, accounts[i]);
            hashes[i] = TreeHash.CustomerLeaf(salts[i], accounts[i], balances[i]);
        }
        for (var i = count; i < size; i++)
        {
            hashes[i] = TreeHash.PaddingLeaf(dailySecret, (ulong)(i - count));
        }

        var order = new int[size];
        for (var i = 0; i < size; i++)
        {
            order[i] = i;
        }
        Array.Sort(order, (a, b) => hashes[a].AsSpan().SequenceCompareTo(hashes[b]));

        var leaves = new Level(size);
        var leafIndexes = new int[count];
        for (var i = 0; i < size; i++)
        {
            var source = order[i];
            hashes[source].CopyTo(leaves.Hash(i));
            if (source < count)
            {
                leaves.Sums[i] = balances[source];
                leafIndexes[source] = i;
            }
        }
        return new MerkleSumTree(BuildLevels(leaves), positions, accounts, salts, balances, leafIndexes, receivables);
    }

    /// <summary>Creates the inclusion path of one customer.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.LedgerUnknown"/> when the customer is not in the tree.</exception>
    public InclusionPath Prove(string customerRef)
    {
        if (!_positions.TryGetValue(customerRef, out var position))
        {
            throw new PobException(ErrorCodes.LedgerUnknown, "The customer is not in the tree.");
        }
        var path = new PathStep[_levels.Length - 1];
        var index = _leafIndexes[position];
        for (var depth = 0; depth < path.Length; depth++)
        {
            var sibling = index ^ 1;
            path[depth] = new PathStep(_levels[depth].Hash(sibling).ToArray(), _levels[depth].Sums[sibling]);
            index >>= 1;
        }
        return new InclusionPath(_accounts[position], _salts[position], _balances[position], _leafIndexes[position], path);
    }

    private static Level[] BuildLevels(Level leaves)
    {
        var levels = new List<Level> { leaves };
        while (levels[^1].Sums.Length > 1)
        {
            var below = levels[^1];
            var level = new Level(below.Sums.Length / 2);
            for (var i = 0; i < level.Sums.Length; i++)
            {
                var left = 2 * i;
                var right = left + 1;
                level.Sums[i] = below.Sums[left] + below.Sums[right];
                TreeHash.Node(below.Hash(left), below.Sums[left], below.Hash(right), below.Sums[right], level.Hash(i));
            }
            levels.Add(level);
        }
        return [.. levels];
    }

    /// <summary>One row of the tree, with hashes stored back to back.</summary>
    private sealed class Level(int count)
    {
        private readonly byte[] _hashes = new byte[count * TreeHash.Size];

        public Amount[] Sums { get; } = new Amount[count];

        public Span<byte> Hash(int index) => _hashes.AsSpan(index * TreeHash.Size, TreeHash.Size);
    }
}
