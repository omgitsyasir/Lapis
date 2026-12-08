using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.Plugins.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Developer;

/// <summary>
/// Developer Options' Force Full Resync in the game menu (the Play button's dropdown and covers' context
/// menu): forgets the cached achievement list, rescans the watched files sending every earned unlock again,
/// and reloads from the server. Hidden while Developer Options are off.
/// </summary>
public sealed class DeveloperMenuExtension(IServiceProvider services) : IContextMenuExtension
{
    public int Order => 1000;

    public IEnumerable<Control> BuildMenuItems(Guid gameId)
    {
        var options = services.GetService<LapisDeveloperOptions>();
        var scanner = services.GetService<BridgeScanner>();

        if (options == null || scanner == null)
            yield break;

        var item = new MenuItem { Header = "Force Full Resync" };
        ToolTip.SetTip(item, "Developer: rescan the game's achievement file and resend every unlock to the server");
        item.Bind(Visual.IsVisibleProperty, new Binding(nameof(LapisDeveloperOptions.Enabled)) { Source = options });

        item.Click += async (_, _) =>
        {
            var logger = services.GetService<ILogger<DeveloperMenuExtension>>();

            try
            {
                var (scan, list) = await scanner.ResyncAsync(gameId, force: true);
                logger?.LogInformation("[Sync] Force full resync done: {Summary}{Server}", scan.Summary,
                    list == null ? " The server couldn't be reached or doesn't track achievements." : "");
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "[Sync] Force full resync of game {GameId} failed", gameId);
            }
        };

        yield return item;
    }
}
