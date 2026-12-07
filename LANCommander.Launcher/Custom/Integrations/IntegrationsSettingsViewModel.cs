using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LANCommander.Custom.Contracts;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Launcher.Custom.Bridges;
using LANCommander.Launcher.Custom.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Launcher.Custom.Integrations;

/// <summary>
/// Settings → Integrations: what the server offers, the Bridge Profile it sends, the player's local
/// override of it (transport, endpoint, field mappings, environment variables), and a connection test.
/// </summary>
public sealed partial class IntegrationsSettingsViewModel : ObservableObject, IDisposable
{
    /// <summary>The transport picker's first entry: keep the server's.</summary>
    public const string ServerTransport = "Server's choice";

    private readonly IServiceProvider _services;
    private readonly LapisCapabilityService _capabilities;
    private readonly BridgeProfileStore _profiles;
    private readonly BridgeConnectionTester _tester;
    private readonly DiagnosticsBundle? _diagnostics;

    /// <summary>
    /// Asks where to save the diagnostics bundle (set by the view, which has the window's file picker):
    /// a writable stream and a name to show, or <c>null</c> when the player cancels.
    /// </summary>
    public Func<string, Task<(Stream Stream, string Name)?>>? PickDiagnosticsTarget { get; set; }

    [ObservableProperty]
    private string _diagnosticsResult = "";

    [ObservableProperty]
    private string _serverStatus = "";

    [ObservableProperty]
    private string _serverProfileText = "";

    [ObservableProperty]
    private string _serverProfileSource = "";

    [ObservableProperty]
    private bool _overrideEnabled;

    [ObservableProperty]
    private string _selectedTransport = ServerTransport;

    [ObservableProperty]
    private string _endpointName = "";

    [ObservableProperty]
    private string _effectiveProfileText = "";

    [ObservableProperty]
    private string _samplePayload = BridgeConnectionTester.DefaultSample;

    [ObservableProperty]
    private string _testResult = "";

    [ObservableProperty]
    private bool _testSucceeded;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = "";

    public IReadOnlyList<string> Transports { get; } =
        new[] { ServerTransport }.Concat(Enum.GetNames<BridgeTransportMode>()).ToList();

    public ObservableCollection<KeyValueRow> FieldMappings { get; } = new();

    public ObservableCollection<KeyValueRow> EnvironmentVariables { get; } = new();

    /// <summary>The Lapis fields mappings can fill, for the help text.</summary>
    public string FieldHelp { get; } = string.Join("\n", BridgePayloadMapper.KnownFields.Select(f => $"{f.Field}: {f.Description}"));

    public string BridgeHelp { get; }

    public IntegrationsSettingsViewModel(IServiceProvider services)
    {
        _services = services;
        _capabilities = services.GetRequiredService<LapisCapabilityService>();
        _profiles = services.GetRequiredService<BridgeProfileStore>();
        _tester = services.GetRequiredService<BridgeConnectionTester>();
        _diagnostics = services.GetService<DiagnosticsBundle>();

        BridgeHelp = string.Join("\n", services.GetServices<IGameBridge>().Select(b => $"{b.Key}: {b.Description}"));

        _capabilities.Changed += OnExternalChange;
        _profiles.Changed += OnExternalChange;

        LoadOverride();
        RefreshDisplay();
    }

    partial void OnOverrideEnabledChanged(bool value) => RefreshEffective();

    partial void OnSelectedTransportChanged(string value) => RefreshEffective();

    partial void OnEndpointNameChanged(string value) => RefreshEffective();

    [RelayCommand]
    private void AddFieldMapping() => FieldMappings.Add(NewRow(FieldMappings));

    [RelayCommand]
    private void AddEnvironmentVariable() => EnvironmentVariables.Add(NewRow(EnvironmentVariables, "LAPIS_"));

    [RelayCommand]
    private async Task CheckServerAsync()
    {
        IsBusy = true;

        try
        {
            await _capabilities.ProbeAsync();
            await _profiles.RefreshDefaultAsync();
            StatusMessage = "Checked the server.";
        }
        finally
        {
            IsBusy = false;
            RefreshDisplay();
        }
    }

    [RelayCommand]
    private void SaveOverride()
    {
        _profiles.SaveOverride(BuildOverride());
        StatusMessage = OverrideEnabled ? "Your override is saved and applies to every game's next launch." : "Saved. Games use the server's profile.";
    }

    [RelayCommand]
    private void RevertOverride()
    {
        LoadOverride();
        StatusMessage = "Back to your saved override.";
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        IsBusy = true;
        TestResult = "Testing...";

        try
        {
            var result = await _tester.TestAsync(BuildEffectiveProfile(), string.IsNullOrWhiteSpace(SamplePayload) ? BridgeConnectionTester.DefaultSample : SamplePayload);

            TestSucceeded = result.Succeeded;
            TestResult = result.Message;
        }
        catch (Exception ex)
        {
            TestSucceeded = false;
            TestResult = "The test failed: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Zips recent logs, the cached Bridge Profile, the capability handshake and redacted settings.</summary>
    [RelayCommand]
    private async Task ExportDiagnosticsAsync()
    {
        if (_diagnostics == null)
            return;

        IsBusy = true;
        DiagnosticsResult = "Exporting...";

        try
        {
            if (PickDiagnosticsTarget == null)
            {
                var path = await _diagnostics.WriteToDirectoryAsync(DiagnosticsBundle.DefaultDirectory);
                DiagnosticsResult = $"Saved to {path}";
                return;
            }

            var target = await PickDiagnosticsTarget(DiagnosticsBundle.SuggestedFileName(DateTime.Now));

            if (target is not { } picked)
            {
                DiagnosticsResult = "";
                return;
            }

            await using (picked.Stream)
                await _diagnostics.WriteAsync(picked.Stream);

            DiagnosticsResult = $"Saved {picked.Name}. Look it over before you share it.";
        }
        catch (Exception ex)
        {
            DiagnosticsResult = "Could not export diagnostics: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void PreviewMapping()
    {
        try
        {
            var unlocks = BridgePayloadMapper.MapAchievementUnlocks(SamplePayload, BuildEffectiveProfile().FieldMappings);

            TestSucceeded = unlocks.Count > 0;
            TestResult = unlocks.Count == 0
                ? "The field mappings find no achievement unlock in the sample."
                : "The sample maps to: " + string.Join(", ", unlocks.Select(u => $"{u.ApiName} at {u.UnlockedAt.ToLocalTime():g}"));
        }
        catch (FormatException ex)
        {
            TestSucceeded = false;
            TestResult = ex.Message;
        }
    }

    internal void Remove(KeyValueRow row)
    {
        FieldMappings.Remove(row);
        EnvironmentVariables.Remove(row);
        RefreshEffective();
    }

    private KeyValueRow NewRow(ObservableCollection<KeyValueRow> _, string key = "")
    {
        var row = new KeyValueRow(this) { Key = key };
        row.PropertyChanged += (_, _) => RefreshEffective();
        return row;
    }

    private void LoadOverride()
    {
        var saved = _profiles.GetOverride();

        OverrideEnabled = saved.Enabled;
        SelectedTransport = saved.Transport?.ToString() ?? ServerTransport;
        EndpointName = saved.EndpointName ?? "";

        Fill(FieldMappings, saved.FieldMappings);
        Fill(EnvironmentVariables, saved.EnvironmentVariables);

        RefreshEffective();
    }

    private void Fill(ObservableCollection<KeyValueRow> rows, Dictionary<string, string> values)
    {
        rows.Clear();

        foreach (var (key, value) in values)
        {
            var row = NewRow(rows, key);
            row.Value = value;
            rows.Add(row);
        }
    }

    private LocalBridgeOverride BuildOverride() => new()
    {
        Enabled = OverrideEnabled,
        Transport = Enum.TryParse<BridgeTransportMode>(SelectedTransport, out var transport) ? transport : null,
        EndpointName = string.IsNullOrWhiteSpace(EndpointName) ? null : EndpointName.Trim(),
        FieldMappings = ToMap(FieldMappings),
        EnvironmentVariables = ToMap(EnvironmentVariables),
    };

    private static Dictionary<string, string> ToMap(IEnumerable<KeyValueRow> rows) => rows
        .Where(r => !string.IsNullOrWhiteSpace(r.Key))
        .GroupBy(r => r.Key.Trim(), StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.Last().Value ?? "", StringComparer.Ordinal);

    /// <summary>The server's default (or the built-in one), with the editor's override applied when it's on.</summary>
    private BridgeProfileDocument BuildEffectiveProfile()
    {
        var profile = _profiles.GetCachedDefault() ?? BridgeProfileStore.BuiltInDefault();

        return OverrideEnabled ? BridgeProfileStore.ApplyOverride(profile, BuildOverride()) : profile;
    }

    private void RefreshDisplay()
    {
        ServerStatus = _capabilities.Kind switch
        {
            LapisServerKind.Lapis => $"Lapis server, API v{_capabilities.Capabilities?.ApiVersion}: {DescribeFeatures()}.",
            LapisServerKind.Stock => "Stock LANCommander server: Lapis integrations are off. A local override still runs bridges, but unlocks stay queued on this computer.",
            LapisServerKind.Incompatible => $"This Lapis server needs a newer launcher (API v{_capabilities.Capabilities?.MinApiVersion} or later). Integrations are off.",
            _ => "Not checked yet. Connect to a server, or check now.",
        };

        var cached = _profiles.GetCachedDefault();

        ServerProfileSource = cached == null
            ? "The server hasn't sent a profile. Games run without bridges unless you override."
            : $"Last received {cached.UpdatedOn.ToLocalTime():g}. Games' own profiles are fetched when they launch.";
        ServerProfileText = cached == null ? "" : JsonSerializer.Serialize(cached, LapisApiClient.Json);

        RefreshEffective();
    }

    private string DescribeFeatures()
    {
        var features = _capabilities.Capabilities?.Features ?? [];

        return features.Count == 0 ? "no features" : string.Join(", ", features);
    }

    private void RefreshEffective()
    {
        try
        {
            EffectiveProfileText = JsonSerializer.Serialize(BuildEffectiveProfile(), LapisApiClient.Json);
        }
        catch (Exception ex)
        {
            EffectiveProfileText = ex.Message;
        }
    }

    private void OnExternalChange() => Dispatcher.UIThread.Post(RefreshDisplay);

    public void Dispose()
    {
        _capabilities.Changed -= OnExternalChange;
        _profiles.Changed -= OnExternalChange;
    }
}

/// <summary>One editable key/value pair (a field mapping or an environment variable).</summary>
public sealed partial class KeyValueRow(IntegrationsSettingsViewModel owner) : ObservableObject
{
    [ObservableProperty]
    private string _key = "";

    [ObservableProperty]
    private string _value = "";

    [RelayCommand]
    private void Remove() => owner.Remove(this);
}
