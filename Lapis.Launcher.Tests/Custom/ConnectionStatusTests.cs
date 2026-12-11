using Lapis.Launcher.Custom.Boot;
using Lapis.Launcher.Custom.Discover;
using Xunit;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>The status chrome's rules (Local is never a warning) and Discover's poster sizes.</summary>
public sealed class ConnectionStatusTests
{
    [Theory]
    // No server: Local, whatever upstream's offline flag says
    [InlineData(LapisConnectionState.None, false, true, ConnectionStatusKind.Local)]
    [InlineData(LapisConnectionState.Offline, false, true, ConnectionStatusKind.Local)]
    [InlineData(LapisConnectionState.Online, false, false, ConnectionStatusKind.Local)]
    // A server: connected when the shell is online
    [InlineData(LapisConnectionState.Online, true, false, ConnectionStatusKind.Connected)]
    [InlineData(LapisConnectionState.None, true, false, ConnectionStatusKind.Connected)]
    // Unreachable, or the player switched to offline mode: the one warning
    [InlineData(LapisConnectionState.Offline, true, true, ConnectionStatusKind.ServerOffline)]
    [InlineData(LapisConnectionState.Online, true, true, ConnectionStatusKind.ServerOffline)]
    // No valid sign-in
    [InlineData(LapisConnectionState.SignedOut, true, true, ConnectionStatusKind.SignedOut)]
    public void The_status_is_local_without_a_server_and_offline_only_with_one(LapisConnectionState state, bool hasServer, bool shellOffline, ConnectionStatusKind expected)
        => Assert.Equal(expected, ConnectionStatusRules.Classify(state, hasServer, shellOffline));

    [Fact]
    public void Only_server_offline_reads_as_offline()
    {
        Assert.Equal("Local", ConnectionStatusRules.Label(ConnectionStatusKind.Local));
        Assert.Equal("Server Connected", ConnectionStatusRules.Label(ConnectionStatusKind.Connected));
        Assert.Equal("Server Offline", ConnectionStatusRules.Label(ConnectionStatusKind.ServerOffline));
    }

    [Theory]
    [InlineData(700, 4)]
    [InlineData(1214, 6)]
    [InlineData(1400, 7)]
    [InlineData(3000, 7)]
    public void Catalog_posters_fill_the_row(double width, int columns)
    {
        var (count, cardWidth, cardHeight) = Lapis.Launcher.Features.Catalog.PosterGrid.Measure(width);

        Assert.Equal(columns, count);
        Assert.True(cardWidth >= Lapis.Launcher.Features.Catalog.PosterGrid.MinWidth - 1);
        Assert.Equal(System.Math.Floor(cardWidth * 1.5), cardHeight);
        Assert.True(count * cardWidth + (count - 1) * Lapis.Launcher.Features.Catalog.PosterGrid.Spacing <= System.Math.Max(width - Lapis.Launcher.Features.Catalog.PosterGrid.Padding, Lapis.Launcher.Features.Catalog.PosterGrid.MinColumns * (Lapis.Launcher.Features.Catalog.PosterGrid.MinWidth + Lapis.Launcher.Features.Catalog.PosterGrid.Spacing)));
    }
}
