using LANCommander.Server.Custom.Data;
using LANCommander.Server.Custom.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace LANCommander.Server.Custom.Settings;

/// <summary>Lapis server settings, stored in <c>Lapis_Settings</c>.</summary>
public sealed class LapisSettingsService(LapisDatabase database)
{
    public const string SteamWebApiKey = "Steam.WebApiKey";

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        return await context.Settings.AsNoTracking()
            .Where(s => s.Key == key)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task SetAsync(string key, string? value, CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        var setting = await context.Settings.FirstOrDefaultAsync(s => s.Key == key, cancellationToken);

        if (setting == null)
        {
            setting = new LapisSetting { Key = key };
            context.Settings.Add(setting);
        }

        setting.Value = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        setting.UpdatedOn = DateTime.UtcNow;

        await context.SaveChangesAsync(cancellationToken);
    }
}
