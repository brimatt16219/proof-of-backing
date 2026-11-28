using Pob.Core;
using Pob.Core.Compact;

namespace Pob.Chain.Tests;

public sealed class ChainSafetyTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1UL)]
    [InlineData(8453UL)]
    [InlineData(10UL)]
    public async Task Other_chains_are_refused_before_anything_is_sent(ulong chainId)
    {
        await using var chain = await AnvilChain.StartAsync(chainId, null);
        (await Should.ThrowAsync<PobException>(() => ChainConnection.SendingAsync(chain.Rpc, chain.Key, Cancel))).Code.ShouldBe(ErrorCodes.ChainNotAllowed);
        (await ChainConnection.ReadOnlyAsync(chain.Rpc, Cancel)).ChainId.ShouldBe(chainId);
    }

    [Fact]
    public void Only_anvil_and_base_sepolia_are_allowed()
    {
        ChainConnection.IsAllowed(31337).ShouldBeTrue();
        ChainConnection.IsAllowed(84532).ShouldBeTrue();
        foreach (var id in new ulong[] { 0, 1, 10, 137, 8453, 42161, 11155111, ulong.MaxValue })
        {
            ChainConnection.IsAllowed(id).ShouldBeFalse();
        }
    }

    [Fact]
    public async Task A_transaction_that_is_never_included_is_reported()
    {
        await using var chain = await AnvilChain.StartAsync(mine: false);
        var connection = await ChainConnection.SendingAsync(chain.Rpc, chain.Key, Cancel);
        connection.InclusionTimeout = TimeSpan.FromSeconds(2);
        var ex = await Should.ThrowAsync<PobException>(() => RegistryClient.DeployAsync(connection, Cancel));
        ex.Code.ShouldBe(ErrorCodes.ChainRpc);
        ex.Message.ShouldContain("0x");
    }

    [Theory]
    [InlineData(ChainConnection.BaseSepolia, null)]
    [InlineData(ChainConnection.Anvil, "prague")]
    public async Task Deployment_works_on_the_base_sepolia_chain_id_and_without_the_precompile(ulong chainId, string? hardfork)
    {
        await using var chain = await AnvilChain.StartAsync(chainId, hardfork);
        var client = await RegistryClient.DeployAsync(await ChainConnection.SendingAsync(chain.Rpc, chain.Key, Cancel), Cancel);
        client.Registry.ShouldNotBe(client.Directory);
    }

    [Fact]
    public void Keys_come_from_a_file_or_the_environment()
    {
        var hex = new string('1', 64);
        ChainKey.Load(null, name => name == "POB_CHAIN_KEY" ? "0x" + hex : null).Hex.ShouldBe(hex);
        Should.Throw<PobException>(() => ChainKey.Load(null, _ => null)).Code.ShouldBe(ErrorCodes.FormatKey);
        Should.Throw<PobException>(() => ChainKey.Parse("short")).Code.ShouldBe(ErrorCodes.FormatKey);
        Should.Throw<FileNotFoundException>(() => ChainKey.Load("no-such-file", _ => hex));

        var path = Path.GetTempFileName();
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            File.WriteAllText(path, hex + "\n");
            ChainKey.Load(path, _ => null).Hex.ShouldBe(hex);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_key_never_shows_itself()
    {
        var hex = new string('1', 64);
        ChainKey.Parse(hex).ToString()!.ShouldNotContain(hex);
    }

    [Fact]
    public void Addresses_ignore_case_and_reject_other_text()
    {
        ChainAddress.Parse("0x" + new string('A', 40)).ShouldBe(ChainAddress.Parse("0x" + new string('a', 40)));
        foreach (var bad in new[] { "", "0x", new string('a', 40), "0x" + new string('g', 40), "0x" + new string('a', 41) })
        {
            Should.Throw<PobException>(() => ChainAddress.Parse(bad)).Code.ShouldBe(ErrorCodes.FormatAddress);
        }
    }

    [Fact]
    public void Unknown_revert_data_has_no_name()
    {
        ContractArtifact.Registry.ErrorName(null).ShouldBeNull();
        ContractArtifact.Registry.ErrorName("0x").ShouldBeNull();
        ContractArtifact.Registry.ErrorName("0xdeadbeef").ShouldBeNull();
    }
}
