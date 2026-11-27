namespace Kestrel.Tests;

public class SmokeTests
{
    [Fact]
    public void Solution_Builds_On_Net10()
    {
        Assert.True(Environment.Version.Major >= 10);
    }
}
