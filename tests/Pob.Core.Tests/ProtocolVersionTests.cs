namespace Pob.Core.Tests;

public class ProtocolVersionTests
{
    [Fact]
    public void Current_version_is_pob_0_1()
    {
        ProtocolVersion.Current.ShouldBe("pob/0.1");
    }
}
