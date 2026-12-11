using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Library;

/// <summary>
/// Helpers for games no server holds (this computer's folders, stores): the library lists them with every other
/// record (<c>LauncherGameStore</c>); these open a record's page from anywhere and reload the library when a sync
/// changes records. Each does nothing without Lapis services (the fixtures).
/// </summary>
public static class RecordLibrary
{
    /// <summary>Whether a record is a game no server holds: it has no Lapis server binding.</summary>
    public static bool IsRecordOnly(GameRecord record)
        => record.SourceBindings.All(b => b.Provider != SourceProviders.LapisServer);

    /// <summary>Whether it can be played here: its base layer's folder is there.</summary>
    public static bool IsInstalled(GameRecord record)
        => record.BaseLayer?.RootPath is { Length: > 0 } root && Directory.Exists(root);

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
    /// Reloads <paramref name="library"/> after a library sync changes records (a folder found or gone), hooked by the navigator when it
    /// creates the library page. Holds the library weakly, so a replaced one is let go.
    /// </summary>
    public static void Follow(Features.Catalog.CatalogViewModel library, IServiceProvider services)
    {
        if (services.GetService<LibrarySyncCoordinator>() is not { } coordinator)
            return;

        var weak = new WeakReference<Features.Catalog.CatalogViewModel>(library);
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

            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = target.LoadAsync());
        };

        coordinator.Synced += handler;

        // New artwork too, so covers fetched after the list was shown appear
        if (services.GetService<RecordArtwork>() is { } artwork)
        {
            Action? artworkHandler = null;

            artworkHandler = () =>
            {
                if (weak.TryGetTarget(out var target))
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = target.LoadAsync());
                else
                    artwork.Changed -= artworkHandler;
            };

            artwork.Changed += artworkHandler;
        }
    }
}
