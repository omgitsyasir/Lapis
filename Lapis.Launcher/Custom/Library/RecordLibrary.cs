using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Models;
using Lapis.Launcher.ViewModels.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DataGame = Lapis.Launcher.Data.Models.Game;
using SdkGame = Lapis.SDK.Models.Game;

namespace Lapis.Launcher.Custom.Library;

/// <summary>
/// The library's view of games only <c>records.db</c> knows (this computer's folders, never a server's game, which
/// <c>LANCommander.db</c> already lists), hooked into upstream's library (<c>LibraryViewModel</c>: the list and
/// opening a game) and the game page's action bar (installed state). Each hook does nothing for any other id,
/// and nothing without Lapis services (the fixtures).
/// </summary>
public static class RecordLibrary
{
    /// <summary>Whether a record is a game no server holds: it has no Lapis server binding.</summary>
    public static bool IsRecordOnly(GameRecord record)
        => record.SourceBindings.All(b => b.Provider != SourceProviders.LapisServer);

    /// <summary>Whether it can be played here: its base layer's folder is there.</summary>
    public static bool IsInstalled(GameRecord record)
        => record.BaseLayer?.RootPath is { Length: > 0 } root && Directory.Exists(root);

    /// <summary>Library items for the record-only games whose ids aren't among <paramref name="shown"/>.</summary>
    public static async Task<IReadOnlyList<GameItemViewModel>> ItemsAsync(IServiceProvider services, IEnumerable<Guid> shown)
    {
        if (services.GetService<GameRecordStore>() is not { } store)
            return [];

        try
        {
            var known = shown.ToHashSet();
            var artwork = services.GetService<RecordArtwork>();

            return (await store.ListAsync())
                .Where(r => IsRecordOnly(r) && !known.Contains(r.Id))
                .Select(r => artwork?.Find(r, SDK.Enums.MediaType.Cover) is { } cover
                    ? new GameItemViewModel(ToDataGame(r), cover, "image/jpeg", inLibrary: true, showInLibraryBadge: false)
                    : new GameItemViewModel(ToDataGame(r), inLibrary: true, showInLibraryBadge: false))
                .ToList();
        }
        catch (Exception ex)
        {
            services.GetService<ILogger<GameRecordStore>>()?.LogWarning(ex, "[Library] This computer's games couldn't be listed");
            return [];
        }
    }

    /// <summary>The game page's model for a record-only game; null for any other id.</summary>
    public static async Task<SdkGame?> DetailsAsync(IServiceProvider services, Guid id)
    {
        if (await RecordOnlyAsync(services, id) is not { } record)
            return null;

        var game = new SdkGame
        {
            Id = record.Id,
            Title = record.Title,
            SortTitle = record.SortTitle,
            Singleplayer = true,
            ReleasedOn = DateTime.MinValue,
            Media = services.GetService<RecordArtwork>()?.MediaFor(record) ?? [],
        };

        Projections.AddOrUpdate(game, record.Id);
        return game;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SdkGame, object> Projections = new();

    /// <summary>
    /// Whether <paramref name="game"/> is a record-only game's page model (from <see cref="DetailsAsync"/>), which
    /// no server holds: the game page asks no server about it (hooked where it loads tools).
    /// </summary>
    public static bool IsRecordOnly(SdkGame? game) => game != null && Projections.TryGetValue(game, out _);

    /// <summary>
    /// For a record-only game, tells the action bar it's in the library and whether it's installed (and where),
    /// so it offers Play; nothing for any other id.
    /// </summary>
    public static async Task ApplyToActionBarAsync(IServiceProvider services, Guid id, Action<bool, string?> apply)
    {
        if (await RecordOnlyAsync(services, id) is not { } record)
            return;

        apply(IsInstalled(record), record.BaseLayer?.RootPath);
    }

    /// <summary>
    /// The id the game page opens a record by: its own id when no server holds it, else its game on
    /// <paramref name="activeServerKey"/>'s server (any server's when that one has none). Null when it has neither.
    /// </summary>
    public static Guid? LibraryGameId(GameRecord record, string? activeServerKey)
    {
        if (IsRecordOnly(record))
            return record.Id;

        var servers = record.SourceBindings.Where(b => b.Provider == SourceProviders.LapisServer).ToList();
        var binding = servers.FirstOrDefault(b => string.Equals(b.Scope, activeServerKey, StringComparison.Ordinal)) ?? servers.FirstOrDefault();

        return binding != null && Guid.TryParse(binding.ExternalKey, out var id) ? id : null;
    }

    /// <summary>
    /// Opens the library's game page for the record holding <paramref name="canonicalId"/> (or an alias of it), so a
    /// game already in the library opens there from anywhere (Discover). False when no record holds it, or it
    /// can't be opened (no shell, the fixtures).
    /// </summary>
    public static async Task<bool> OpenAsync(IServiceProvider services, string canonicalId)
    {
        if (services.GetService<GameRecordStore>() is not { } store
            || services.GetService<ViewModels.MainWindowViewModel>() is not { } main)
            return false;

        try
        {
            if (await store.FindByCanonicalIdAsync(canonicalId) is not { } record
                || LibraryGameId(record, services.GetService<LapisServerProvider>()?.Scope) is not { } gameId)
                return false;

            await main.ShellViewModel.NavigateToGameByIdAsync(gameId);
            return true;
        }
        catch (Exception ex)
        {
            services.GetService<ILogger<GameRecordStore>>()?.LogWarning(ex, "[Library] {CanonicalId} couldn't be opened from the library", canonicalId);
            return false;
        }
    }

    /// <summary>
    /// Reloads <paramref name="library"/> after a library sync changes records (a folder found or gone), hooked in
    /// <c>LibraryViewModel</c>'s constructor. Holds the library weakly, so a replaced one is let go.
    /// </summary>
    public static void Follow(ViewModels.LibraryViewModel library, IServiceProvider services)
    {
        if (services.GetService<LibrarySyncCoordinator>() is not { } coordinator)
            return;

        var weak = new WeakReference<ViewModels.LibraryViewModel>(library);
        Action<LibrarySyncResult>? handler = null;

        handler = result =>
        {
            if (!weak.TryGetTarget(out var target))
            {
                coordinator.Synced -= handler;
                return;
            }

            if (result.Created + result.Linked + result.Updated == 0)
                return;

            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = target.LoadGamesAsync());
        };

        coordinator.Synced += handler;

        // New artwork too, so covers fetched after the list was shown appear
        if (services.GetService<RecordArtwork>() is { } artwork)
        {
            Action? artworkHandler = null;

            artworkHandler = () =>
            {
                if (weak.TryGetTarget(out var target))
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = target.LoadGamesAsync());
                else
                    artwork.Changed -= artworkHandler;
            };

            artwork.Changed += artworkHandler;
        }
    }

    private static async Task<GameRecord?> RecordOnlyAsync(IServiceProvider services, Guid id)
    {
        if (id == Guid.Empty || services.GetService<GameRecordStore>() is not { } store)
            return null;

        try
        {
            return await store.GetAsync(id) is { } record && IsRecordOnly(record) ? record : null;
        }
        catch
        {
            return null;
        }
    }

    private static DataGame ToDataGame(GameRecord record) => new()
    {
        Id = record.Id,
        Title = record.Title,
        SortTitle = record.SortTitle,
        Installed = IsInstalled(record),
        InstallDirectory = record.BaseLayer?.RootPath,
        Singleplayer = true,
        AutoUpdate = false,
        ShowInLibrary = true,
    };
}
