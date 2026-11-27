using Pob.Core;

namespace Pob.Publisher.Tests;

public class ScaffoldTests
{
    [Fact]
    public void Test_project_references_the_core_library()
    {
        typeof(ProtocolVersion).Assembly.GetName().Name.ShouldBe("Pob.Core");
    }
}
