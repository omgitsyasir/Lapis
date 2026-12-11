using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Custom;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Custom.Sources;
using Lapis.Launcher.Records;
using Lapis.Launcher.Services;
using Lapis.Launcher.ViewModels;
using Lapis.SDK.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Discover;

/// <summary>Which Steam AppIDs are in My Library (records.db's <c>steam:</c> ids and their aliases).</summary>
public sealed class DiscoverLibrary(IServiceProvider services)
{
    public async Task<HashSet<int>> AppIdsAsync()
    {
        var ids = new HashSet<int>();

        if (services.GetService<GameRecordStore>() is not { } store)
            return ids;

        try
        {
            // A record that moved from its Steam id still owns it (records.db keeps the old id as an alias)
            foreach (var record in await store.ListAsync())
                foreach (var canonicalId in record.Aliases.Select(a => a.CanonicalId).Prepend(record.CanonicalId))
                    if (SteamAppId(canonicalId) is { } id)
                        ids.Add(id);
        }
        catch
        {
            // No records: nothing shows as owned
        }

        return ids;
    }

    public async Task<bool> ContainsAsync(int appId)
    {
        if (services.GetService<GameRecordStore>() is not { } store)
            return false;

        try
        {
            return await store.FindByCanonicalIdAsync(CanonicalId(appId)) != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>The canonical id of a Steam game.</summary>
    public static string CanonicalId(int appId) => GameIdentity.ForSteam(appId.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToString();

    public static int? SteamAppId(string? canonicalId)
        => canonicalId != null && canonicalId.StartsWith("steam:", StringComparison.OrdinalIgnoreCase)
           && int.TryParse(canonicalId.AsSpan(6), out var id) && id > 0 ? id : null;
}
