using System.Text.Json.Nodes;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Server.Custom.Bridges;
using Shouldly;

namespace LANCommander.Server.Tests.Custom;

public class BridgeProfileServiceTests
{
    [Fact]
    public void BuiltInDefaultIsValid() =>
        BridgeProfileService.Validate(BridgeProfileService.BuiltInDefault()).ShouldBeEmpty();

    [Fact]
    public void GameProfileMergesOverTheDefault()
    {
        var defaults = BridgeProfileService.BuiltInDefault();
        defaults.Bridges.Add(new BridgeProfileEntry { Bridge = "presence.log-tail", Settings = new JsonObject { ["path"] = "a.log" } });

        var gameId = Guid.NewGuid();
        var game = new BridgeProfileDocument
        {
            GameId = gameId,
            Transport = BridgeTransportMode.FileWatch,
            EnvironmentVariables = { ["LAPIS_GAME_ID"] = "override", ["EXTRA"] = "1" },
            Bridges = [new BridgeProfileEntry { Bridge = "presence.log-tail", Settings = new JsonObject { ["path"] = "b.log" } }],
        };

        var merged = BridgeProfileService.Merge(defaults, game, gameId);

        merged.GameId.ShouldBe(gameId);
        merged.Transport.ShouldBe(BridgeTransportMode.FileWatch);
        merged.EndpointName.ShouldBe(defaults.EndpointName);
        merged.EnvironmentVariables["LAPIS_GAME_ID"].ShouldBe("override");
        merged.EnvironmentVariables["EXTRA"].ShouldBe("1");
        merged.EnvironmentVariables.ShouldContainKey("LAPIS_BRIDGE_ENDPOINT");
        merged.Bridges.ShouldHaveSingleItem().Settings!["path"]!.GetValue<string>().ShouldBe("b.log");

        // The default itself is left as it was
        defaults.Bridges.Single().Settings!["path"]!.GetValue<string>().ShouldBe("a.log");
    }

    [Fact]
    public void InvalidProfilesAreRejected()
    {
        var errors = BridgeProfileService.Validate(new BridgeProfileDocument
        {
            SchemaVersion = BridgeProfileDocument.CurrentSchemaVersion + 1,
            Transport = BridgeTransportMode.LocalHttp,
            EndpointName = "http://example.com/",
            EnvironmentVariables = { ["1BAD"] = "x" },
            Bridges = [new BridgeProfileEntry { Bridge = "Not A Key" }],
        });

        errors.Count.ShouldBe(4);
    }
}
