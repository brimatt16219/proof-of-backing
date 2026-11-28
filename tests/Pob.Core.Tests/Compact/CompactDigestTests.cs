using FsCheck.Xunit;
using Pob.Core.Compact;

namespace Pob.Core.Tests.Compact;

/// <summary>
/// Digests from spec section 6. Expected values were computed with Python hashlib, independently of this code.
/// </summary>
public class CompactDigestTests
{
    private const ulong AsOf = 1795669199; // 2026-11-25T23:59:59-05:00

    private static CompactAttestation Attestation() =>
        new("acme-pay-checking", "FBO-001", AsOf, new Amount(2640000000), "9f2c41d08a7b6e35");

    private static CompactStatement Statement() => new()
    {
        ProgramId = "acme-pay-checking",
        Seq = 412,
        AsOfUnix = AsOf,
        RootHash = Fill(0x11),
        RootSum = new Amount(2639870000),
        TreeSize = 65536,
        AttestedCash = new Amount(2640000000),
        AddsTotal = Amount.Zero,
        SubtractsTotal = new Amount(95000),
        Receivables = new Amount(41200),
        Status = StatementStatus.Pass,
        PreviousDigest = Fill(0x22),
    };

    private static byte[] Fill(byte value) => [.. Enumerable.Repeat(value, 32)];

    [Fact]
    public void Program_and_fbo_keys_match_independent_values()
    {
        Hex.Encode(CompactKeys.ForProgram("acme-pay-checking")).ShouldBe("9ba453d39f265a11ad985e26a01eff8b81c98f7771ebdf45008e5ccd53e3afd2");
        Hex.Encode(CompactKeys.ForFboAccount("FBO-001")).ShouldBe("f8c1579785c681ddcabaa17fd545d506b532696ad40953f6ea747dbccb61c61e");
    }

    [Fact]
    public void Attestation_digest_matches_independent_value()
    {
        Attestation().Preimage().Length.ShouldBe(127);
        Hex.Encode(Attestation().Digest()).ShouldBe("717b1c4d0d7f6dc09f2145f8241cca28de842fa29c365c58f82e6c79c323fd2a");
    }

    [Fact]
    public void Statement_digest_matches_independent_value()
    {
        Statement().Preimage().Length.ShouldBe(174);
        Hex.Encode(Statement().Digest()).ShouldBe("6ea04a5ade063401d39b086f12c7d175eaccd95a479a091ae7e1b1f54cf52edc");
    }

    [Fact]
    public void Every_attestation_field_changes_the_digest()
    {
        var a = Attestation();
        CompactAttestation[] variants =
        [
            a with { ProgramId = "other" },
            a with { FboAccountId = "FBO-002" },
            a with { AsOfUnix = AsOf + 1 },
            a with { LedgerBalance = new Amount(2640000001) },
            a with { Nonce = "9f2c41d08a7b6e36" },
        ];
        AllDistinct([a.Digest(), .. variants.Select(v => v.Digest())]);
    }

    [Fact]
    public void Every_statement_field_changes_the_digest()
    {
        var s = Statement();
        CompactStatement[] variants =
        [
            s with { ProgramId = "other" },
            s with { Seq = 413 },
            s with { AsOfUnix = AsOf + 1 },
            s with { RootHash = Fill(0x12) },
            s with { RootSum = new Amount(1) },
            s with { TreeSize = 131072 },
            s with { AttestedCash = new Amount(1) },
            s with { AddsTotal = new Amount(1) },
            s with { SubtractsTotal = new Amount(1) },
            s with { Receivables = new Amount(1) },
            s with { Status = StatementStatus.Fail },
            s with { PreviousDigest = Fill(0x23) },
        ];
        AllDistinct([s.Digest(), .. variants.Select(v => v.Digest())]);
    }

    [Theory]
    [InlineData(31, 32)]
    [InlineData(32, 33)]
    public void Wrong_hash_lengths_are_rejected(int root, int previous)
    {
        var s = Statement() with { RootHash = new byte[root], PreviousDigest = new byte[previous] };
        Should.Throw<PobException>(() => s.Preimage()).Code.ShouldBe(ErrorCodes.CompactFormat);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Status_outside_one_to_three_is_rejected(int status)
    {
        var s = Statement() with { Status = (StatementStatus)status };
        Should.Throw<PobException>(() => s.Preimage()).Code.ShouldBe(ErrorCodes.CompactFormat);
    }

    [Property]
    public bool Keys_differ_exactly_when_ids_differ(int a, int b) =>
        (a == b) == CompactKeys.ForProgram($"p{a}").AsSpan().SequenceEqual(CompactKeys.ForProgram($"p{b}"));

    private static void AllDistinct(byte[][] digests) =>
        digests.Select(d => Hex.Encode(d)).Distinct().Count().ShouldBe(digests.Length);
}
