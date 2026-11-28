using System.Numerics;
using FsCheck.Xunit;
using Pob.Core.Tree;

namespace Pob.Core.Tests.Tree;

public class InclusionVerifierTests
{
    private const string Customer = "c3";

    private static readonly MerkleSumTree Tree = Build([.. Enumerable.Range(0, 10).Select(i => (long)(i * 100))]);

    private static MerkleSumTree Build(long[] balances, int min = 16) => MerkleSumTree.Build(
        TreeFixture.Context,
        TreeFixture.Secret,
        [.. balances.Select((b, i) => new LedgerEntry($"c{i}", b))],
        min);

    private static string? Check(InclusionPath proof, TreeCommitment? commitment = null, string customer = Customer, string program = TreeFixture.Program) =>
        InclusionVerifier.Check(proof, program, customer, commitment ?? Tree.Commitment);

    private static InclusionPath Valid() => Tree.Prove(Customer);

    [Fact]
    public void Valid_proof_passes()
    {
        Check(Valid()).ShouldBeNull();
    }

    [Fact]
    public void Another_customer_or_program_fails_on_the_account()
    {
        Check(Valid(), customer: "c4").ShouldBe(ErrorCodes.ProofAccount);
        Check(Valid(), program: "other").ShouldBe(ErrorCodes.ProofAccount);
    }

    [Fact]
    public void Shortened_and_lengthened_paths_fail()
    {
        var proof = Valid();
        Check(proof with { Path = [.. proof.Path.Take(3)] }).ShouldBe(ErrorCodes.ProofPathLength);
        Check(proof with { Path = [.. proof.Path, proof.Path[0]] }).ShouldBe(ErrorCodes.ProofPathLength);
        Check(proof with { Path = [] }).ShouldBe(ErrorCodes.ProofPathLength);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-16)]
    [InlineData(15)]
    [InlineData(int.MinValue)]
    public void Tree_size_must_be_a_positive_power_of_two(int size)
    {
        Check(Valid(), Tree.Commitment with { TreeSize = size }).ShouldBe(ErrorCodes.ProofPathLength);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(16)]
    [InlineData(int.MaxValue)]
    public void Leaf_index_must_be_inside_the_tree(int index)
    {
        Check(Valid() with { LeafIndex = index }).ShouldBe(ErrorCodes.ProofLeafIndex);
    }

    [Fact]
    public void Every_other_leaf_index_fails()
    {
        var proof = Valid();
        foreach (var index in Enumerable.Range(0, 16).Where(i => i != proof.LeafIndex))
        {
            Check(proof with { LeafIndex = index }).ShouldBe(ErrorCodes.ProofRootMatch);
        }
    }

    [Fact]
    public void Understated_balance_fails()
    {
        var proof = Valid();
        Check(proof with { Balance = proof.Balance - new Amount(1) }).ShouldBe(ErrorCodes.ProofRootMatch);
    }

    [Fact]
    public void Sibling_sums_that_overflow_fail_instead_of_wrapping()
    {
        var proof = Valid();
        Check(proof with { Path = [.. proof.Path.Select(p => p with { Sum = Amount.MaxValue })] }).ShouldBe(ErrorCodes.ProofOverflow);
    }

    [Fact]
    public void Summation_attack_with_the_same_total_fails()
    {
        // Moving value between the node and its sibling keeps the parent total, which fooled the original Maxwell tree.
        var proof = Valid();
        var first = proof.Path[0];
        var attack = proof with
        {
            Balance = proof.Balance - new Amount(50),
            Path = [first with { Sum = first.Sum + new Amount(50) }, .. proof.Path.Skip(1)],
        };
        Check(attack).ShouldBe(ErrorCodes.ProofRootMatch);
    }

    [Fact]
    public void Wrong_root_hash_or_sum_fails()
    {
        var c = Tree.Commitment;
        Check(Valid(), c with { RootHash = new byte[32] }).ShouldBe(ErrorCodes.ProofRootMatch);
        Check(Valid(), c with { RootSum = c.RootSum + new Amount(1) }).ShouldBe(ErrorCodes.ProofRootMatch);
    }

    [Fact]
    public void Wrong_length_salt_or_sibling_fails()
    {
        var proof = Valid();
        Check(proof with { Salt = new byte[31] }).ShouldBe(ErrorCodes.TreeFormat);
        Check(proof with { Path = [proof.Path[0] with { Hash = new byte[33] }, .. proof.Path.Skip(1)] }).ShouldBe(ErrorCodes.TreeFormat);
        Check(proof, Tree.Commitment with { RootHash = new byte[31] }).ShouldBe(ErrorCodes.TreeFormat);
    }

    [Fact]
    public void Single_leaf_tree_has_an_empty_path()
    {
        var tree = Build([77], 1);
        var proof = tree.Prove("c0");
        proof.Path.ShouldBeEmpty();
        InclusionVerifier.Check(proof, TreeFixture.Program, "c0", tree.Commitment).ShouldBeNull();
    }

    [Property]
    public bool Root_sum_is_the_total_and_every_proof_verifies(int[] raw)
    {
        var balances = (raw ?? []).Select(b => (long)b).ToArray();
        var tree = Build(balances, 1);
        var total = balances.Where(b => b > 0).Sum();
        var owed = -balances.Where(b => b < 0).Sum();
        return tree.Commitment.RootSum.Value == (ulong)total
            && tree.Receivables.Value == (ulong)owed
            && balances.Select((_, i) => $"c{i}").All(c => InclusionVerifier.Check(tree.Prove(c), TreeFixture.Program, c, tree.Commitment) is null);
    }

    [Property]
    public bool Ledger_order_does_not_change_the_root(int[] raw, int seed)
    {
        var entries = (raw ?? []).Select((b, i) => new LedgerEntry($"c{i}", b)).ToArray();
        var shuffled = entries.ToArray();
        new Random(seed).Shuffle(shuffled);
        var a = MerkleSumTree.Build(TreeFixture.Context, TreeFixture.Secret, entries, 1).Commitment;
        var b = MerkleSumTree.Build(TreeFixture.Context, TreeFixture.Secret, shuffled, 1).Commitment;
        return a.RootHash.Span.SequenceEqual(b.RootHash.Span) && a.RootSum == b.RootSum;
    }

    [Property(MaxTest = 30)]
    public bool Changing_any_byte_of_a_proof_makes_it_fail(int[] raw, byte change)
    {
        var tree = Build([.. (raw ?? []).Select(b => (long)b), 5]);
        var customer = $"c{(raw ?? []).Length}";
        var flip = change == 0 ? (byte)1 : change;
        return Mutations(tree.Prove(customer), flip)
            .All(m => InclusionVerifier.Check(m, TreeFixture.Program, customer, tree.Commitment) is not null);
    }

    private static IEnumerable<InclusionPath> Mutations(InclusionPath proof, byte flip)
    {
        for (var i = 0; i < 32; i++)
        {
            yield return proof with { Account = Flip(proof.Account, i, flip) };
            yield return proof with { Salt = Flip(proof.Salt, i, flip) };
        }
        foreach (var value in FlipAmount(proof.Balance, flip))
        {
            yield return proof with { Balance = value };
        }
        for (var i = 0; i < 4; i++)
        {
            yield return proof with { LeafIndex = proof.LeafIndex ^ (flip << (8 * i)) };
        }
        for (var level = 0; level < proof.Path.Count; level++)
        {
            for (var i = 0; i < 32; i++)
            {
                yield return Replace(proof, level, proof.Path[level] with { Hash = Flip(proof.Path[level].Hash, i, flip) });
            }
            foreach (var value in FlipAmount(proof.Path[level].Sum, flip))
            {
                yield return Replace(proof, level, proof.Path[level] with { Sum = value });
            }
        }
    }

    private static InclusionPath Replace(InclusionPath proof, int level, PathStep step)
    {
        var path = proof.Path.ToArray();
        path[level] = step;
        return proof with { Path = path };
    }

    private static byte[] Flip(ReadOnlyMemory<byte> bytes, int index, byte flip)
    {
        var copy = bytes.ToArray();
        copy[index] ^= flip;
        return copy;
    }

    // Values above 2^62 - 1 are left out because Amount cannot hold them; parsing rejects them.
    private static IEnumerable<Amount> FlipAmount(Amount amount, byte flip) =>
        Enumerable.Range(0, 8)
            .Select(i => amount.Value ^ ((ulong)flip << (8 * i)))
            .Where(v => BitOperations.LeadingZeroCount(v) >= 2)
            .Select(v => new Amount(v));
}
