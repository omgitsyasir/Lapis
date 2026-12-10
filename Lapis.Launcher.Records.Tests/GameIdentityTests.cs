using Shouldly;

namespace Lapis.Launcher.Records.Tests;

public class GameIdentityTests
{
    [Theory]
    [InlineData("steam:70", "steam", "70")]
    [InlineData("STEAM:70", "steam", "70")]
    [InlineData("gog:1207658924", "gog", "1207658924")]
    [InlineData("local:half-life", "local", "half-life")]
    [InlineData("epic:Fortnite", "epic", "Fortnite")]
    public void Parses(string value, string ns, string key)
    {
        GameIdentity.TryParse(value, out var identity).ShouldBeTrue();
        identity.ShouldBe(new GameIdentity(ns, key));
        identity.ToString().ShouldBe($"{ns}:{key}");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("steam")]
    [InlineData(":70")]
    [InlineData("steam:")]
    [InlineData("steam:abc")]
    [InlineData("gog:12a")]
    [InlineData("loc al:x")]
    [InlineData("local:has space")]
    [InlineData("local:tab\there")]
    public void Refuses(string? value) => GameIdentity.TryParse(value, out _).ShouldBeFalse();

    [Fact]
    public void Refuses_ids_over_the_maximum_length()
        => GameIdentity.TryParse("local:" + new string('a', GameIdentity.MaxLength), out _).ShouldBeFalse();

    [Fact]
    public void Steam_ids_drop_leading_zeros()
    {
        GameIdentity.ForSteam("00070").ToString().ShouldBe("steam:70");
        Should.Throw<ArgumentException>(() => GameIdentity.ForSteam("70a"));
    }

    [Theory]
    [InlineData("Half-Life 2: Episode One", "half-life-2-episode-one")]
    [InlineData("Pokémon Ünïcode", "pokemon-unicode")]
    [InlineData("  DOOM  (1993) ", "doom-1993")]
    [InlineData("!!!", "game")]
    [InlineData("", "game")]
    [InlineData(null, "game")]
    public void Slugs(string? title, string slug) => GameIdentity.Slug(title).ShouldBe(slug);

    [Fact]
    public void Long_slugs_are_cut_without_a_trailing_hyphen()
    {
        var slug = GameIdentity.Slug(string.Join(' ', Enumerable.Repeat("abcdefghi", 20)));

        slug.Length.ShouldBeLessThanOrEqualTo(GameIdentity.MaxSlugLength);
        slug.ShouldNotEndWith("-");
    }
}
