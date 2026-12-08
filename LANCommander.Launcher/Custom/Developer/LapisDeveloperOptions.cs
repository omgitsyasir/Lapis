using System;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Developer;

/// <summary>
/// Settings → Developer Options: whether the developer tools show (the bridge status pill, Test Unlock,
/// Force Full Resync, the dev log viewer) and whether bridges, launches and sync log every step. Kept in
/// <see cref="LapisStore"/>, not upstream's settings file, and the same for every server.
/// </summary>
public sealed partial class LapisDeveloperOptions : ObservableObject
{
    private const string StoreKey = "developer-options";

    private readonly LapisStore _store;
    private readonly ILogger<LapisDeveloperOptions>? _logger;
    private bool _loading;

    /// <summary>Developer tools show in the launcher.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVerbose))]
    private bool _enabled;

    /// <summary>Bridges, launches and sync log every step (only while <see cref="Enabled"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVerbose))]
    private bool _verboseLogging;

    public LapisDeveloperOptions(LapisStore store, ILogger<LapisDeveloperOptions>? logger = null)
    {
        _store = store;
        _logger = logger;
        Load();
    }

    /// <summary>Verbose bridge, launch and sync logging is on.</summary>
    public bool IsVerbose => Enabled && VerboseLogging;

    partial void OnEnabledChanged(bool value) => Save();

    partial void OnVerboseLoggingChanged(bool value) => Save();

    private void Load()
    {
        _loading = true;

        try
        {
            if (_store.Get(StoreKey) is { } json && JsonSerializer.Deserialize<Saved>(json) is { } saved)
            {
                Enabled = saved.Enabled;
                VerboseLogging = saved.VerboseLogging;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Ignoring unreadable developer options");
        }
        finally
        {
            _loading = false;
        }
    }

    private void Save()
    {
        if (_loading)
            return;

        try
        {
            _store.Set(StoreKey, JsonSerializer.Serialize(new Saved(Enabled, VerboseLogging)));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Developer options couldn't be saved");
        }
    }

    private sealed record Saved(bool Enabled, bool VerboseLogging);
}
