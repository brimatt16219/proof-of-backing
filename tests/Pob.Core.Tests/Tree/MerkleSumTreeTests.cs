using Pob.Core.Tree;

namespace Pob.Core.Tests.Tree;

/// <summary>
/// Construction rules from spec section 3. Expected values come from a separate Python implementation.
/// </summary>
public class MerkleSumTreeTests
{
    private static readonly LedgerEntry[] Three =
    [
        new("cus_000001", 125000),
        new("cus_000002", -4100),
        new("cus_000003", 310000),
    ];

    private static MerkleSumTree Build(IReadOnlyList<LedgerEntry> entries, int minTreeSize = 4) =>
        MerkleSumTree.Build(TreeFixture.Context, TreeFixture.Secret, entries, minTreeSize);

    [Fact]
    public void Leaf_hashes_match_independent_values()
    {
        var acct = TreeHash.Account(TreeFixture.Program, "cus_000001");
        var salt = TreeHash.Salt(TreeFixture.Secret, TreeFixture.Context, acct);

        Hex.Encode(acct).ShouldBe("2ce9abd20313a00e0fc214d36a4cf674da7eade0bc2c1864b3d322cc42d5b82f");
        Hex.Encode(salt).ShouldBe("d5fc1cfbd26362294e4884476c341cff522b568f90cad425b39bdc79d73773f3");
        Hex.Encode(TreeHash.CustomerLeaf(salt, acct, new Amount(125000))).ShouldBe("2b8de0dbf9a7fbf9171740deaa7964cc3b18f5c821959785754e563d4949d54b");
        Hex.Encode(TreeHash.PaddingLeaf(TreeFixture.Secret, 0)).ShouldBe("1214957b9b443466008933a22481929ef17cd8c6c3651b908037849db3278137");
    }

    [Theory]
    [InlineData(3, 4, 4, "92f4c8da702b0b67c39ebe78375014c372cabcb8410f3e9389e9187e38063dba", 435000UL)]
    [InlineData(3, 1024, 1024, "9d419ab11c4ef7dcc86d7338be8d9d4e1d4dfe495090c81a2acd4ee2c8f54c52", 435000UL)]
    [InlineData(3, 5, 8, "602dcae25a53d327b32728d9e85e244261faf4f2c1d8af5e19539d3304fdb0d5", 435000UL)]
    [InlineData(1, 1, 1, "2b8de0dbf9a7fbf9171740deaa7964cc3b18f5c821959785754e563d4949d54b", 125000UL)]
    [InlineData(0, 4, 4, "705f98f1683942c51b303e3ec601beb7620ce1608d57a465202f8e03560662f1", 0UL)]
    public void Roots_match_independent_values(int count, int min, int size, string root, ulong sum)
    {
        var tree = Build(Three[..count], min);

        tree.Commitment.TreeSize.ShouldBe(size);
        Hex.Encode(tree.Commitment.RootHash.Span).ShouldBe(root);
        tree.Commitment.RootSum.ShouldBe(new Amount(sum));
    }

    [Fact]
    public void Proof_matches_independent_values()
    {
        var proof = Build(Three).Prove("cus_000001");

        proof.LeafIndex.ShouldBe(2);
        proof.Balance.ShouldBe(new Amount(125000));
        proof.Path.Select(p => $"{Hex.Encode(p.Hash.Span)}:{p.Sum}").ShouldBe(
        [
            "5075acad3bd7b029af7293dc06e9366537cdbf24f5d3196107ee88ffd55cffd8:310000",
            "61ef714b8ce70230675bb6dab26b2197d9e78f6627765aae5ae49d50b4ab6a76:0",
        ]);
    }

    [Fact]
    public void Overdrawn_customers_get_a_zero_leaf_and_count_as_receivables()
    {
        var tree = Build(Three);

        tree.Receivables.ShouldBe(new Amount(4100));
        var proof = tree.Prove("cus_000002");
        proof.Balance.ShouldBe(Amount.Zero);
        InclusionVerifier.Check(proof, TreeFixture.Program, "cus_000002", tree.Commitment).ShouldBeNull();
    }

    [Theory]
    [InlineData(1023, 1024)]
    [InlineData(1024, 1024)]
    [InlineData(1025, 2048)]
    public void Default_tier_is_the_next_power_of_two_from_1024(int count, int size)
    {
        var entries = Enumerable.Range(0, count).Select(i => new LedgerEntry($"c{i}", 1)).ToArray();
        MerkleSumTree.Build(TreeFixture.Context, TreeFixture.Secret, entries).Commitment.TreeSize.ShouldBe(size);
    }

    [Fact]
    public void Salts_and_leaf_hashes_change_every_day()
    {
        var other = TreeFixture.Context with { AsOf = "2026-11-26T23:59:59-05:00" };
        var a = Build(Three).Prove("cus_000001");
        var b = MerkleSumTree.Build(other, TreeFixture.Secret, Three, 4).Prove("cus_000001");

        b.Account.ToArray().ShouldBe(a.Account.ToArray());
        b.Salt.ToArray().ShouldNotBe(a.Salt.ToArray());
    }

    [Fact]
    public void Duplicate_customers_are_an_error()
    {
        LedgerEntry[] entries = [new("a", 1), new("b", 2), new("a", 3)];
        Should.Throw<PobException>(() => Build(entries)).Code.ShouldBe(ErrorCodes.LedgerDuplicate);
    }

    [Fact]
    public void Totals_above_the_limit_are_an_error()
    {
        var max = (long)Amount.MaxValue.Value;
        Should.Throw<PobException>(() => Build([new("a", max), new("b", 1)])).Code.ShouldBe(ErrorCodes.AmountOverflow);
        Should.Throw<PobException>(() => Build([new("a", -max), new("b", -1)])).Code.ShouldBe(ErrorCodes.AmountOverflow);
        Build([new("a", max), new("b", 0)]).Commitment.RootSum.ShouldBe(Amount.MaxValue);
    }

    [Theory]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    [InlineData(1L << 62)]
    [InlineData(-(1L << 62))]
    public void Balances_outside_the_range_are_an_error(long balance)
    {
        Should.Throw<PobException>(() => Build([new("a", balance)])).Code.ShouldBe(ErrorCodes.AmountOverflow);
    }

    [Fact]
    public void Empty_customer_ref_is_an_error()
    {
        Should.Throw<PobException>(() => Build([new("", 1)])).Code.ShouldBe(ErrorCodes.LedgerFormat);
    }

    [Fact]
    public void Secret_must_be_32_bytes()
    {
        Should.Throw<PobException>(() => MerkleSumTree.Build(TreeFixture.Context, new byte[31], Three)).Code.ShouldBe(ErrorCodes.TreeFormat);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(MerkleSumTree.MaxTreeSize + 1)]
    public void Min_tree_size_must_be_in_range(int min)
    {
        Should.Throw<PobException>(() => Build(Three, min)).Code.ShouldBe(ErrorCodes.TreeFormat);
    }

    [Fact]
    public void Proving_an_unknown_customer_is_an_error()
    {
        Should.Throw<PobException>(() => Build(Three).Prove("nobody")).Code.ShouldBe(ErrorCodes.LedgerUnknown);
    }
}

internal static class TreeFixture
{
    public const string Program = "acme-pay-checking";

    public static TreeContext Context { get; } = new(Program, "2026-11-25T23:59:59-05:00");

    public static byte[] Secret { get; } = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];
}
