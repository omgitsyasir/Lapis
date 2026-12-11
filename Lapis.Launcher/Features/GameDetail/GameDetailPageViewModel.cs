using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Core.Catalog;

namespace Lapis.Launcher.Features.GameDetail;

/// <summary>
/// The one game page, for every <see cref="GameState"/> and every source: a hero, logo and poster from local
/// files, a state-driven action bar from <see cref="GameCapabilities"/>, tabs (Overview, Achievements, Saves &amp;
/// Sync, Files &amp; Packaging) and the Compatibility &amp; Features card. It binds only to Core; server-only actions
/// (Report Issue, cloud saves) appear only when the capability says a server serves the game.
/// </summary>
public sealed partial class GameDetailPageViewModel : FeaturePageViewModel, IDisposable
{
    private readonly ICatalogService _catalog;
    private readonly IGameActions _actions;
    private readonly FeatureNav _from;

    public GameDetailPageViewModel(GameEntity game, ICatalogService catalog, IGameActions actions, FeatureNav from = FeatureNav.Library)
    {
        _catalog = catalog;
        _actions = actions;
        _from = from;
        _game = game;
        Apply(game);
        _catalog.Changed += OnCatalogChanged;
    }

    public override string PageTitle => Game.Title;

    /// <summary>The rail entry the player came from stays lit.</summary>
    public override FeatureNav Nav => _from;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle))]
    private GameEntity _game;

    [ObservableProperty]
    private GameCapabilities _capabilities = GameCapabilities.None;

    [ObservableProperty]
    private string _primaryLabel = "";

    [ObservableProperty]
    private bool _primaryEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string? _status;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverview), nameof(IsAchievements), nameof(IsSaves), nameof(IsFiles))]
    private DetailTab _tab = DetailTab.Overview;

    public bool HasStatus => !string.IsNullOrEmpty(Status);

    public bool IsOverview => Tab == DetailTab.Overview;
    public bool IsAchievements => Tab == DetailTab.Achievements;
    public bool IsSaves => Tab == DetailTab.Saves;
    public bool IsFiles => Tab == DetailTab.Files;

    public ObservableCollection<CompatibilityRow> Compatibility { get; } = [];

    /// <summary>The sources a Get can use, for the split button's menu.</summary>
    public ObservableCollection<GameSource> InstallSources { get; } = [];

    public bool HasManySources => InstallSources.Count > 1;

    // Art: local files first, remote second (the entity's artwork says which)
    public string? PosterUrl => Game.Artwork.Poster?.Best;
    public string? HeroUrl => Game.Artwork.Hero?.Best ?? Game.Artwork.Header?.Best;
    public string? LogoUrl => Game.Artwork.Logo?.Best;
    public IReadOnlyList<string> Screenshots => Game.Artwork.Screenshots.Select(s => s.Best).Where(b => b != null).Select(b => b!).ToList();

    public string? Description => Game.Metadata.Description ?? Game.Metadata.ShortDescription;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public string Developers => string.Join(", ", Game.Metadata.Developers);
    public string Publishers => string.Join(", ", Game.Metadata.Publishers);
    public string Genres => string.Join(", ", Game.Metadata.Genres);
    public string Released => Game.Metadata.ReleasedOn?.ToString("d MMM yyyy") ?? "";

    public string StateLabel => Game.State switch
    {
        GameState.Catalog => "NOT IN LIBRARY",
        GameState.Available => "AVAILABLE",
        GameState.Queued => "QUEUED",
        GameState.Transferring => "DOWNLOADING",
        GameState.Staged => "NEEDS SETUP",
        GameState.Installed => "INSTALLED",
        GameState.Running => "RUNNING",
        _ => "BROKEN",
    };

    public string? StateDetail => Game.StateDetail;

    public string PlaytimeText => Game.Play.SessionCount == 0 ? "Not played yet" : FormatPlaytime(Game.Play.Playtime) + (Game.Play.LastPlayedOn is { } last ? $" · last played {last.ToLocalTime():d MMM yyyy}" : "");

    public string AchievementsText => Game.Achievements is { Total: > 0 } a ? $"{a.Unlocked} / {a.Total} achievements" : "";

    public string InstallFolder => Game.Install?.Directory ?? "";
    public string TreeHash => Game.Install?.TreeHash ?? "Not hashed yet";
    public string Version => Game.Install?.Version ?? "";
    public string Executable => Game.Install?.ExecutablePath ?? "";
    public bool HasInstall => Game.Install != null;

    // Actions shown only when the capability says so
    public bool ShowVerify => Capabilities.CanVerifyTreeHash;
    public bool ShowShare => Capabilities.CanShareP2P;
    public bool ShowConfigure => Capabilities.CanConfigureOverlay && Game.State == GameState.Installed;
    public bool ShowReportIssue => Capabilities.CanReportIssue;
    public bool ShowCloudStatus => Capabilities.ShowsServerCloudStatus;
    public bool ShowOpenFolder => HasInstall;

    private void Apply(GameEntity game)
    {
        Game = game;
        Capabilities = _catalog.CapabilitiesOf(game);
        var (label, enabled) = GameCompatibility.Primary(game, Capabilities);
        PrimaryLabel = label;
        PrimaryEnabled = enabled && !IsBusy;

        Compatibility.Clear();

        foreach (var row in GameCompatibility.For(game, Capabilities))
            Compatibility.Add(row);

        InstallSources.Clear();

        foreach (var source in InstallSourcesFor(game))
            InstallSources.Add(source);

        foreach (var name in new[]
                 {
                     nameof(PosterUrl), nameof(HeroUrl), nameof(LogoUrl), nameof(Screenshots), nameof(Description), nameof(HasDescription),
                     nameof(Developers), nameof(Publishers), nameof(Genres), nameof(Released), nameof(StateLabel), nameof(StateDetail),
                     nameof(PlaytimeText), nameof(AchievementsText), nameof(InstallFolder), nameof(TreeHash), nameof(Version), nameof(Executable),
                     nameof(HasInstall), nameof(ShowVerify), nameof(ShowShare), nameof(ShowConfigure), nameof(ShowReportIssue),
                     nameof(ShowCloudStatus), nameof(ShowOpenFolder), nameof(HasManySources),
                 })
            OnPropertyChanged(name);
    }

    private IReadOnlyList<GameSource> InstallSourcesFor(GameEntity game)
    {
        // Capabilities already decided whether a server can deliver it; the sources are what could
        var serverKey = game.Sources.FirstOrDefault(s => s.Kind == GameSourceKind.Server)?.Scope;
        var serverOnline = Capabilities.CanManageServerLibrary;
        return GameCompatibility.InstallSources(game, serverOnline, serverKey);
    }

    private void OnCatalogChanged(object? sender, EventArgs e)
    {
        if (!Game.HasRecord)
            return;

        _ = Task.Run(async () =>
        {
            var fresh = await _catalog.GetAsync(Game.Id);

            if (fresh != null)
                Dispatcher.UIThread.Post(() => Apply(fresh));
        });
    }

    [RelayCommand]
    private void ShowTab(DetailTab tab) => Tab = tab;

    /// <summary>The primary action: Play, Configure &amp; Play, Get, or Verify.</summary>
    [RelayCommand]
    private async Task Primary()
    {
        switch (Game.State)
        {
            case GameState.Installed or GameState.Staged:
                await RunAsync(() => _actions.PlayAsync(Game));
                break;
            case GameState.Broken:
                await Verify();
                break;
            case GameState.Available or GameState.Catalog:
                if (InstallSources.FirstOrDefault() is { } source)
                    await Install(source);
                break;
        }
    }

    [RelayCommand]
    private Task Install(GameSource? source) => source == null ? Task.CompletedTask : RunAsync(() => _actions.InstallAsync(Game, source));

    [RelayCommand]
    private Task Verify() => RunAsync(() => _actions.VerifyAsync(Game));

    [RelayCommand]
    private Task Share() => RunAsync(() => _actions.ShareAsync(Game));

    [RelayCommand]
    private Task OpenFolder() => RunAsync(() => _actions.OpenFolderAsync(Game));

    [RelayCommand]
    private Task ReportIssue() => RunAsync(() => _actions.ReportIssueAsync(Game));

    /// <summary>Runs an action: one at a time, its message shown, a failure is words and never an exception.</summary>
    private async Task RunAsync(Func<Task<ActionResult>> action)
    {
        if (IsBusy)
            return;

        IsBusy = true;
        PrimaryEnabled = false;
        Status = null;

        try
        {
            var result = await action();
            Status = result.Message;
        }
        catch (Exception ex)
        {
            Status = ex.Message;
        }
        finally
        {
            IsBusy = false;
            Apply(Game.HasRecord ? await _catalog.GetAsync(Game.Id) ?? Game : Game);
        }
    }

    private static string FormatPlaytime(TimeSpan time)
        => time.TotalHours >= 1 ? $"{(int)time.TotalHours} h {time.Minutes} min" : $"{Math.Max(1, (int)time.TotalMinutes)} min";

    public void Dispose() => _catalog.Changed -= OnCatalogChanged;
}
