using System;
using LANCommander.Launcher.Custom.Saves;
using Xunit;

namespace LANCommander.Launcher.Tests.Custom;

public class LapisSaveLineageTests
{
    [Fact]
    public void SaveRoutesRecogniseUploadsAndLatestDownloadsOnly()
    {
        var game = Guid.NewGuid();

        Assert.Equal(SaveRouteKind.Upload, SaveRoutes.Parse($"/api/Saves/Game/{game}/Upload", out var uploaded));
        Assert.Equal(game, uploaded);

        Assert.Equal(SaveRouteKind.LatestDownload, SaveRoutes.Parse($"/API/saves/game/{game}/latest/download/", out var downloaded));
        Assert.Equal(game, downloaded);

        Assert.Equal(SaveRouteKind.None, SaveRoutes.Parse($"/api/Saves/Game/{game}/Latest", out _));
        Assert.Equal(SaveRouteKind.None, SaveRoutes.Parse($"/api/Saves/{game}/Download", out _));
        Assert.Equal(SaveRouteKind.None, SaveRoutes.Parse("/api/Saves/Game/not-a-guid/Upload", out _));
        Assert.Equal(SaveRouteKind.None, SaveRoutes.Parse(null, out _));
    }

    [Fact]
    public void AnArmedRollbackIsTakenOnceAndOnlyForItsGame()
    {
        // The rollback is kept in memory; the store and capabilities aren't touched
        var lineage = new SaveLineage(null!, null!);
        var game = Guid.NewGuid();
        var parent = Guid.NewGuid();

        lineage.ArmRollback(game, parent);

        Assert.False(lineage.TakeRollback(Guid.NewGuid(), out _));
        Assert.True(lineage.TakeRollback(game, out var taken));
        Assert.Equal(parent, taken);
        Assert.False(lineage.TakeRollback(game, out _));

        lineage.ArmRollback(game, parent);
        lineage.DisarmRollback(game);
        Assert.False(lineage.TakeRollback(game, out _));
    }
}
