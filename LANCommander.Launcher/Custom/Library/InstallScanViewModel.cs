using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace LANCommander.Launcher.Custom.Library;

/// <summary>Settings → Games → Scan Install Directories: scan, tick the matches to keep, add them.</summary>
public sealed partial class InstallScanViewModel(InstallScanService scanner, Func<bool> isOnline) : ObservableObject
{
    public ObservableCollection<InstallScanRow> Rows { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(AdoptCommand))]
    private bool _busy;

    [ObservableProperty]
    private string _status = "";

    public bool HasRows => Rows.Count > 0;

    private bool CanScan() => !Busy;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        if (!isOnline())
        {
            Status = "Connect to your server to scan: the folders are matched against its games.";
            return;
        }

        Busy = true;
        Status = "Scanning...";
        Rows.Clear();
        OnPropertyChanged(nameof(HasRows));

        try
        {
            var found = await Task.Run(() => scanner.ScanAsync());

            foreach (var candidate in found)
                Rows.Add(new InstallScanRow(candidate));

            Status = found.Count switch
            {
                0 => "No games found that aren't installed already.",
                1 => "Found 1 game. Check it's right, then add it.",
                _ => $"Found {found.Count} games. Tick the ones that are right, then add them.",
            };
        }
        catch (Exception ex)
        {
            Status = "Couldn't scan: " + ex.Message;
        }
        finally
        {
            Busy = false;
            OnPropertyChanged(nameof(HasRows));
            AdoptCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanAdopt() => !Busy && Rows.Any(r => r.Selected && !r.Done);

    [RelayCommand(CanExecute = nameof(CanAdopt))]
    private async Task AdoptAsync()
    {
        Busy = true;
        var added = 0;
        var failed = 0;

        try
        {
            foreach (var row in Rows.Where(r => r.Selected && !r.Done).ToList())
            {
                row.Result = "Adding...";
                var error = await Task.Run(() => scanner.AdoptAsync(row.Candidate));

                if (error == null)
                {
                    row.Done = true;
                    row.Result = "Added";
                    added++;
                }
                else
                {
                    row.Result = "Failed: " + error;
                    failed++;
                }
            }

            Status = failed == 0 ? $"Added {added} game{(added == 1 ? "" : "s")} to your library." : $"Added {added}; {failed} failed.";
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Lets the Add button follow the rows' ticks.</summary>
    public void SelectionChanged() => AdoptCommand.NotifyCanExecuteChanged();
}

public sealed partial class InstallScanRow : ObservableObject
{
    public InstallScanRow(InstallScanCandidate candidate)
    {
        Candidate = candidate;
        _selected = candidate.Match.IsStrong;
    }

    public InstallScanCandidate Candidate { get; }

    public string Title => Candidate.Match.Game.Title;

    public string FolderPath => Candidate.Folder.Path;

    public string Reason => "Matched by " + Candidate.Match.Reason;

    public bool IsGuess => !Candidate.Match.IsStrong;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle))]
    private bool _selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle))]
    private bool _done;

    [ObservableProperty]
    private string _result = "";

    public bool CanToggle => !Done;
}
