using System;
using System.Threading.Tasks;
using Lapis.Launcher.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Library;

/// <summary>
/// The Play button's way into <see cref="LocalGameRunner"/>, hooked at the top of
/// <c>GameActionBarViewModel.PlayAsync</c>: a game id that names a record no server holds is
/// run from its record. Anything else (and any launcher without Lapis services, such as the fixtures) is left to
/// upstream's flow.
/// </summary>
public static class LocalGamePlay
{
    /// <summary>
    /// Plays <paramref name="gameId"/> from its record when it's a record-only game, and returns true; false when
    /// upstream's flow should play it. Shows its own errors.
    /// </summary>
    public static async Task<bool> TryPlayAsync(IServiceProvider services, Guid gameId, string? title, Action<string?> setStatus, Action<bool> setStarting)
    {
        if (services.GetService<LocalGameRunner>() is not { } runner)
            return false;

        var logger = services.GetService<ILogger<LocalGameRunner>>();

        try
        {
            using (var scope = services.CreateScope())
            {
                // A server's game plays through the server's flow; a record no server holds plays here
                if (scope.ServiceProvider.GetService<GameService>() is { } games && await games.GetAsync(gameId) is { FromServer: true })
                    return false;
            }
        }
        catch (Exception ex)
        {
            // The game couldn't be read: still try the record
            logger?.LogDebug(ex, "[Launch] {GameId} couldn't be checked for a server", gameId);
        }

        LocalGameLaunch? launch;

        try
        {
            launch = await runner.PrepareAsync(gameId);
        }
        catch (InvalidOperationException ex)
        {
            await Lapis.Launcher.Views.AlertOverlay.ShowAsync("Failed to Launch", ex.Message);
            return true;
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "[Launch] {GameId} couldn't be prepared", gameId);
            await Lapis.Launcher.Views.AlertOverlay.ShowAsync("Failed to Launch", ex.Message);
            return true;
        }

        if (launch == null)
            return false;

        var (action, cancelled) = await Lapis.Launcher.Views.GameActionsOverlay.ChoosePlayActionAsync(title ?? launch.Record.Title, launch.Actions);

        if (cancelled)
            return true;

        if (action == null)
        {
            await Lapis.Launcher.Views.AlertOverlay.ShowAsync("Failed to Launch", "This game has no action that plays it.");
            return true;
        }

        setStarting(true);
        setStatus($"Starting {action.Name}...");

        try
        {
            await runner.RunAsync(launch, action);
            setStatus(null);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "[Launch] {Title} failed to run", launch.Record.Title);
            setStatus($"Failed to start: {ex.Message}");
            await Lapis.Launcher.Views.AlertOverlay.ShowAsync("Failed to Launch", ex.Message);
        }
        finally
        {
            setStarting(false);
        }

        return true;
    }
}
