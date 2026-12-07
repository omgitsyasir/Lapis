using System;
using LANCommander.Launcher.Custom;
using LANCommander.Launcher.Services.Protocol;
using Xunit;

namespace LANCommander.Launcher.Tests.Custom;

/// <summary>
/// Lapis registers lapis:// with the OS, leaving lancommander:// to a stock launcher, and still opens
/// stock links passed to it directly.
/// </summary>
public class LapisProtocolTests
{
    private const string GameId = "0b9f7d6e-1c7a-4a5e-9d0e-3f1b2c4d5e6f";

    [Fact]
    public void RegistersTheLapisScheme()
    {
        Assert.Equal("lapis", ProtocolRequest.Scheme);
        Assert.Equal("lapis-url-handler.desktop", ProtocolHandlerRegistration.LinuxDesktopFileName);
    }

    [Theory]
    [InlineData("lapis://game/x", true)]
    [InlineData("LAPIS:anything", true)]
    [InlineData("lancommander://game/x", true)]
    [InlineData("lapisx://game/x", false)]
    [InlineData("https://lapis/game/x", false)]
    public void RecognisesLapisAndStockLinks(string value, bool expected) =>
        Assert.Equal(expected, ProtocolRequest.IsProtocolUrl(value));

    [Theory]
    [InlineData("lapis")]
    [InlineData("lancommander")]
    public void ParsesPlayLinksInEitherScheme(string scheme)
    {
        Assert.True(ProtocolRequest.TryParse($"{scheme}://game/{GameId}/play?Name=Player", out var request, out var error), error);
        Assert.Equal(ProtocolRequestKind.PlayGame, request!.Kind);
        Assert.Equal(Guid.Parse(GameId), request.GameId);
        Assert.Equal("Player", request.Parameters["Name"]);
    }

    [Fact]
    public void LinuxHandlerEntryNamesLapis()
    {
        var entry = ProtocolHandlerRegistration.BuildLinuxDesktopEntry("/opt/lapis/LANCommander.Launcher");

        Assert.Contains("Name=Lapis\n", entry);
        Assert.Contains("Comment=Opens lapis:// links\n", entry);
        Assert.Contains("MimeType=x-scheme-handler/lapis;\n", entry);
    }
}
