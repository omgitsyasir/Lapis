using LANCommander.Custom.Contracts;
using LANCommander.Server.Custom;
using Microsoft.AspNetCore.Http.HttpResults;
using Shouldly;

namespace LANCommander.Server.Tests.Custom;

public class LapisEndpointsTests
{
    [Fact]
    public void CapabilitiesListArchiveImport()
    {
        var result = LapisEndpoints.GetCapabilities().ShouldBeOfType<Ok<LapisCapabilities>>();

        result.Value!.Features.ShouldContain(LapisApi.Features.AchievementArchiveImport);
        result.Value.Features.ShouldContain(LapisApi.Features.AchievementProgress);
    }

    [Fact]
    public void ArchiveImportRouteIsUnderTheGame()
    {
        var gameId = Guid.Parse("11111111-2222-3333-4444-555555555555");

        LapisApi.Routes.ImportAchievementsFromArchive(gameId)
            .ShouldBe("/api/Custom/Games/11111111-2222-3333-4444-555555555555/Achievements/ImportFromArchive");
    }
}
