using LANCommander.Server.Custom.Bridges;
using Shouldly;

namespace LANCommander.Server.Tests.Custom;

public class BridgeProfileTextTests
{
    [Fact]
    public void PairsRoundTripAndReportBadLines()
    {
        var errors = new List<string>();

        var pairs = BridgeProfileText.ParsePairs("A=1\r\n\n B = x=y \nbroken\n=nokey", "environment variable", errors);

        pairs.ShouldBe(new Dictionary<string, string> { ["A"] = "1", ["B"] = "x=y" });
        errors.Count.ShouldBe(2);
        BridgeProfileText.FormatPairs(pairs).ShouldBe("A=1\nB=x=y");
    }

    [Fact]
    public void BridgesParseFromJson()
    {
        var errors = new List<string>();

        var bridges = BridgeProfileText.ParseBridges("""[{ "bridge": "presence.log-tail", "settings": { "path": "a.log" } }]""", errors);

        errors.ShouldBeEmpty();
        bridges.ShouldHaveSingleItem().Bridge.ShouldBe("presence.log-tail");

        BridgeProfileText.ParseBridges("not json", errors).ShouldBeEmpty();
        errors.ShouldHaveSingleItem();
    }
}
