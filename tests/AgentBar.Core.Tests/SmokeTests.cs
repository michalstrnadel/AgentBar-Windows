namespace AgentBar.Core.Tests;

public class SmokeTests
{
    [Fact]
    public void CoreAssemblyLoads() => Assert.NotNull(typeof(AgentBar.Core.CoreInfo).Assembly);
}
