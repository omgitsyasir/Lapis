using DiscoverItem = Lapis.Launcher.Core.Discover.DiscoverItem;
using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Discover;

namespace Lapis.Launcher.Features.Catalog;

/// <summary>A poster card: one game of a catalog page, from a record or from a provider's shelf.</summary>
public sealed partial class CatalogCardViewModel : ObservableObject
{
    public CatalogCardViewModel(CatalogKey key, string title)
    {
        Key = key;
        Title = title;
    }

    public CatalogKey Key { get; }

    public string Title { get; }

    /// <summary>The record, when the game has one: a card for it opens the record's page in its local state.</summary>
    public Guid? RecordId { get; init; }

    /// <summary>A local path first, a remote URL second (<see cref="ArtworkImage.Best"/>).</summary>
    public string? PosterUrl { get; init; }

    public string? HeaderUrl { get; init; }

    public string? HeroUrl { get; init; }

    public GameState? State { get; init; }

    public IReadOnlyList<string> Genres { get; init; } = [];

    public string? SourceLabel { get; init; }

    public DateTime? LastPlayedOn { get; init; }

    /// <summary>The corner badge: where the game stands for the player, or null for a plain catalog item.</summary>
    public string? Badge => State switch
    {
        GameState.Installed => "INSTALLED",
        GameState.Running => "RUNNING",
        GameState.Staged => "NEEDS SETUP",
        GameState.Broken => "BROKEN",
        GameState.Queued or GameState.Transferring => "DOWNLOADING",
        GameState.Available => "AVAILABLE",
        _ => RecordId != null ? "IN LIBRARY" : null,
    };

    public bool HasBadge => Badge != null;

    public bool HasPoster => !string.IsNullOrEmpty(PosterUrl);

    public static CatalogCardViewModel From(GameEntity game) => new(game.CatalogKey, game.Title)
    {
        RecordId = game.HasRecord ? game.Id : null,
        PosterUrl = game.Artwork.Poster?.Best,
        HeaderUrl = game.Artwork.Header?.Best,
        HeroUrl = game.Artwork.Hero?.Best,
        State = game.HasRecord ? game.State : null,
        Genres = game.Metadata.Genres,
        LastPlayedOn = game.Play.LastPlayedOn,
        SourceLabel = game.Sources.FirstOrDefault()?.Label,
    };

    /// <param name="owned">The library's record for the item, when it has one.</param>
    public static CatalogCardViewModel From(DiscoverItem item, GameEntity? owned = null)
        => owned != null
            ? From(owned).with0(item)
            : new(item.Key, item.Title) { PosterUrl = item.PosterUrl, HeaderUrl = item.HeaderUrl };
}

internal static class CatalogCardExtensions
{
    /// <summary>An owned game keeps its local art but takes the provider's when it has none.</summary>
    public static CatalogCardViewModel with0(this CatalogCardViewModel card, DiscoverItem item)
        => card.HasPoster ? card : new CatalogCardViewModel(card.Key, card.Title)
        {
            RecordId = card.RecordId,
            State = card.State,
            Genres = card.Genres,
            PosterUrl = item.PosterUrl,
            HeaderUrl = card.HeaderUrl ?? item.HeaderUrl,
            HeroUrl = card.HeroUrl,
            SourceLabel = card.SourceLabel,
            LastPlayedOn = card.LastPlayedOn,
        };
}

/// <summary>A titled row of cards.</summary>
public sealed record CatalogShelfViewModel(string Title, IReadOnlyList<CatalogCardViewModel> Items)
{
    public string Count => Items.Count.ToString();
}
