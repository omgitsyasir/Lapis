using Lapis.SDK.Plugins;

namespace Lapis.SDK.Tests.Plugins;

public class PluginLoadContextTests
{
    [Theory]
    [InlineData("Lapis.SDK")]
    [InlineData("Lapis.Server.Plugins")]
    [InlineData("Lapis.Server.ImportExport")]
    [InlineData("Lapis.Server.ImportExport.SomeFutureAssembly")]
    [InlineData("Lapis.Server.UI")]
    public void HostContractAssembliesAreShared(string assemblyName) =>
        Assert.True(PluginLoadContext.IsShared(assemblyName));

    [Fact]
    public void PluginPrivateAssembliesAreNotShared() =>
        Assert.False(PluginLoadContext.IsShared("Example.Plugin.Dependency"));
}
