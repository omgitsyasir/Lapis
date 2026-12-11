using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Custom.Boot;

/// <summary>
/// The empty library's way in (zero-gate boot), hooked into <c>GamesListView</c>'s empty state: "Add Local Games"
/// (a folder of games, and the folders with programs a scan found, which are only added once the player says so)
/// and "Connect a Server" (Sign In when there's a server but no sign-in; hidden when signed in). Only on the
/// library, and only when Lapis is running (not in the fixtures).
/// </summary>
public sealed class OnboardingCards : StackPanel
{
    private LapisBoot? _boot;
    private LocalFolderProvider? _folders;
    private LocalLibrarySettings? _settings;
    private readonly TextBlock _found = Label("", 0.7);
    private readonly Button _addFound = ActionButton("Add Them", primary: false);
    private readonly Border _serverCard;
    private readonly TextBlock _serverText = Label("", 0.6);
    private readonly Button _serverButton = ActionButton("Connect", primary: true);

    public OnboardingCards()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 16;
        HorizontalAlignment = HorizontalAlignment.Center;
        Margin = new Thickness(0, 12, 0, 0);
        IsVisible = false;

        var choose = ActionButton("Choose Folder…", primary: true);
        choose.Click += async (_, _) => await ChooseFolderAsync();
        _addFound.Click += (_, _) => AddFound();

        Children.Add(Card("+ Add Local Games",
            Label("Games already on this computer: pick a folder that holds them. Your install folders are scanned on their own.", 0.6),
            _found, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { choose, _addFound } }));

        _serverButton.Click += async (_, _) =>
        {
            if (_boot == null)
                return;

            if (_boot.State == LapisConnectionState.None)
                _boot.ShowConnectServer();
            else
                await _boot.ShowSignIn();
        };

        _serverCard = Card("+ Connect a Server", _serverText, _serverButton);
        Children.Add(_serverCard);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _boot = LapisBoot.Current;
        _folders = App.Services?.GetService<LocalFolderProvider>();
        _settings = App.Services?.GetService<LocalLibrarySettings>();

        if (_boot != null)
            _boot.Changed += OnChanged;

        if (_folders != null)
            _folders.CandidatesChanged += OnChanged;

        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_boot != null)
            _boot.Changed -= OnChanged;

        if (_folders != null)
            _folders.CandidatesChanged -= OnChanged;

        _boot = null;
        _folders = null;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Refresh();
    }

    private void OnChanged() => Dispatcher.UIThread.Post(Refresh);

    private void Refresh()
    {
        IsVisible = _boot != null && DataContext is Features.Catalog.CatalogViewModel { Mode: Features.Catalog.CatalogMode.Library };

        var candidates = _folders?.Candidates.Count ?? 0;
        _found.IsVisible = _addFound.IsVisible = candidates > 0;
        _found.Text = candidates == 1 ? "1 folder with programs was found." : $"{candidates} folders with programs were found.";

        var state = _boot?.State ?? LapisConnectionState.None;
        _serverCard.IsVisible = state != LapisConnectionState.Online;
        _serverButton.Content = state == LapisConnectionState.None ? "Connect" : "Sign In";
        _serverText.Text = state == LapisConnectionState.None
            ? "A Lapis server adds its games, cloud saves and achievements. Optional: this computer's games play without one."
            : $"Sign in to {_boot?.ServerName ?? "your server"} for its games, cloud saves and achievements.";
    }

    private async System.Threading.Tasks.Task ChooseFolderAsync()
    {
        if (_settings == null || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;

        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a folder of games", AllowMultiple = false });

        if (picked.FirstOrDefault()?.TryGetLocalPath() is { Length: > 0 } path)
            _settings.AddRoot(path);
    }

    private void AddFound()
    {
        if (_settings == null || _folders == null)
            return;

        foreach (var candidate in _folders.Candidates.ToList())
            _settings.Include(candidate.Folder);
    }

    private static Border Card(string title, params Control[] content)
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold });
        panel.Children.AddRange(content);

        var card = new Border { Width = 300, Padding = new Thickness(16), Child = panel };
        card.Classes.Add("Card");
        return card;
    }

    private static TextBlock Label(string text, double opacity)
        => new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = opacity };

    private static Button ActionButton(string text, bool primary)
    {
        var button = new Button { Content = text, Padding = new Thickness(12, 6) };
        button.Classes.Add(primary ? "Primary" : "Secondary");
        return button;
    }
}

/// <summary>
/// The Depot's empty state without a signed-in server: Connect (no server) or Sign In, hooked into
/// <c>DepotView.axaml</c>. Hidden when signed in, and when Lapis isn't running.
/// </summary>
public sealed class DepotConnectPrompt : Button
{
    private LapisBoot? _boot;

    protected override Type StyleKeyOverride => typeof(Button);

    public DepotConnectPrompt()
    {
        Classes.Add("Primary");
        Padding = new Thickness(16, 8);
        HorizontalAlignment = HorizontalAlignment.Center;
        IsVisible = false;
        Click += async (_, _) =>
        {
            if (_boot is not { } boot)
                return;

            if (boot.State == LapisConnectionState.None)
                boot.ShowConnectServer();
            else
                await boot.ShowSignIn();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _boot = LapisBoot.Current;

        if (_boot != null)
            _boot.Changed += Refresh;

        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_boot != null)
            _boot.Changed -= Refresh;

        _boot = null;
    }

    private void Refresh()
    {
        IsVisible = _boot is { } boot && boot.State != LapisConnectionState.Online;
        Content = _boot?.State == LapisConnectionState.None ? "Connect a Server" : "Sign In";
    }
}
