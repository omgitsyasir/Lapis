using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.P2P;

namespace Lapis.Launcher.Features.Transfers;

/// <summary>
/// The one transfer card, for a server download, a depot tool run, a peer swarm and packaging alike: the game's
/// cover and title, a source badge, steps, progress, speed and time left, the last line, and what the player can
/// do (Stop, Resume, Discard, Open). A failure is its message and a button, never an exception.
/// </summary>
public sealed partial class TransferCardViewModel : ObservableObject
{
    public TransferCardViewModel(Guid id, string title)
    {
        Id = id;
        Title = title;
    }

    public Guid Id { get; }

    [ObservableProperty]
    private string _title;

    [ObservableProperty]
    private string? _coverPath;

    /// <summary>Where it comes from: Server, a depot tool's name, Peer swarm.</summary>
    [ObservableProperty]
    private string _sourceLabel = "";

    [ObservableProperty]
    private GameSourceKind _sourceKind;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsActive), nameof(HasError), nameof(IsFinished))]
    private TransferStatus _status;

    [ObservableProperty]
    private string? _step;

    /// <summary>0..1, or null while the size isn't known.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProgress), nameof(PercentText))]
    private double? _progress;

    [ObservableProperty]
    private string _detailText = "";

    [ObservableProperty]
    private string _speedText = "";

    [ObservableProperty]
    private string _remainingText = "";

    [ObservableProperty]
    private string? _lastLine;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorText;

    [ObservableProperty]
    private string? _errorAction;

    [ObservableProperty]
    private bool _canResume;

    [ObservableProperty]
    private bool _canOpen;

    [ObservableProperty]
    private IReadOnlyList<string> _log = [];

    /// <summary>Stop (while active), Resume, Discard and Open, set by whoever owns the transfer.</summary>
    public Func<Task>? StopAction { get; init; }

    public Func<Task>? ResumeAction { get; init; }

    public Func<Task>? DiscardAction { get; init; }

    public Func<Task>? OpenAction { get; init; }

    public bool HasProgress => Progress != null;

    public string PercentText => Progress is { } p ? $"{Math.Round(p * 100):0}%" : "";

    public bool IsActive => Status is TransferStatus.Queued or TransferStatus.Running or TransferStatus.Paused;

    public bool IsFinished => Status is TransferStatus.Completed;

    public bool HasError => !string.IsNullOrEmpty(ErrorText);

    public string StatusText => Status switch
    {
        TransferStatus.Queued => "QUEUED",
        TransferStatus.Running => Step ?? "DOWNLOADING",
        TransferStatus.Paused => "PAUSED",
        TransferStatus.Completed => "DONE",
        TransferStatus.Failed => "FAILED",
        TransferStatus.Cancelled => "STOPPED",
        _ => "INTERRUPTED",
    };

    [RelayCommand]
    private Task Stop() => StopAction?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private Task Resume() => ResumeAction?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private Task Discard() => DiscardAction?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private Task Open() => OpenAction?.Invoke() ?? Task.CompletedTask;

    /// <summary>Takes what <paramref name="job"/> says now (the manager's job is the truth).</summary>
    public void Update(TransferJob job)
    {
        Title = job.Title;
        Status = job.Status;
        SourceKind = job.SourceKind;
        SourceLabel = job.SourceLabel ?? SourceNameOf(job);
        Step = job.Steps.FirstOrDefault(s => s.Status == TransferStatus.Running)?.Name ?? job.Steps.LastOrDefault()?.Name;
        Progress = job.Progress ?? (job.BytesTotal is > 0 ? Math.Clamp((double)job.BytesDone / job.BytesTotal.Value, 0, 1) : null);
        DetailText = job.BytesTotal is > 0 ? $"{FormatBytes(job.BytesDone)} / {FormatBytes(job.BytesTotal.Value)}" : job.BytesDone > 0 ? FormatBytes(job.BytesDone) : "";
        SpeedText = job.IsActive && job.BytesPerSecond is > 0 ? FormatBytes((long)job.BytesPerSecond.Value) + "/s" : "";
        RemainingText = job.EstimatedRemaining is { } eta ? FormatEta(eta) : "";
        Log = job.LogTail;
        LastLine = job.LogTail.LastOrDefault();
        ErrorText = job.Error?.Message;
        ErrorAction = job.Error?.Action;
        CanResume = job.CanResume;
        CanOpen = job.Status == TransferStatus.Completed && !string.IsNullOrEmpty(job.Destination);
    }

    public static TransferCardViewModel From(TransferJob job)
    {
        var card = new TransferCardViewModel(job.Id, job.Title);
        card.Update(job);
        return card;
    }

    private static string SourceNameOf(TransferJob job) => job.Kind switch
    {
        TransferKind.ServerDownload => "Server",
        TransferKind.Swarm => "Peer swarm",
        TransferKind.Packaging => "Packaging",
        _ => job.SourceKind == GameSourceKind.Depot ? "Depot tool" : "Download",
    };

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var size = (double)bytes;
        var unit = 0;

        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return $"{size:0.#} {units[unit]}";
    }

    public static string FormatEta(TimeSpan time)
        => time.TotalHours >= 1 ? $"{(int)time.TotalHours} h {time.Minutes} min left" : time.TotalMinutes >= 1 ? $"{(int)time.TotalMinutes} min left" : "under a minute left";
}

/// <summary>An incoming offer from a paired device: Approve (with a folder and a free-space check) or Reject.</summary>
public sealed partial class OfferCardViewModel : ObservableObject
{
    private readonly IP2PService _p2p;
    private readonly Func<string> _defaultFolder;

    public OfferCardViewModel(TransferOffer offer, string fromName, IP2PService p2p, Func<string> defaultFolder, Func<Task<string?>>? pickFolder = null)
    {
        Offer = offer;
        FromName = fromName;
        _p2p = p2p;
        _defaultFolder = defaultFolder;
        PickFolder = pickFolder;
        _folder = defaultFolder();
    }

    public TransferOffer Offer { get; }

    public string FromName { get; }

    public string Title => Offer.Title;

    public string SizeText => Offer.SizeBytes > 0 ? TransferCardViewModel.FormatBytes(Offer.SizeBytes) : "size unknown";

    /// <summary>Set by the view: the OS folder picker.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    /// <summary>Where the game would go; chosen with the picker.</summary>
    [ObservableProperty]
    private string _folder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    private string? _problem;

    public bool HasProblem => !string.IsNullOrEmpty(Problem);

    /// <summary>Raised when the offer is answered, so the page can drop it.</summary>
    public event EventHandler? Answered;

    [RelayCommand]
    private async Task Browse()
    {
        if (PickFolder != null && await PickFolder() is { Length: > 0 } picked)
            Folder = System.IO.Path.Combine(picked, TitleFolder);
    }

    [RelayCommand]
    private async Task Approve()
    {
        var result = await _p2p.RespondToOfferAsync(Offer.OfferId, true, Folder);

        if (result.Ok)
            Answered?.Invoke(this, EventArgs.Empty);
        else
            Problem = result.Problem ?? "The offer couldn't be accepted.";
    }

    [RelayCommand]
    private async Task Reject()
    {
        await _p2p.RespondToOfferAsync(Offer.OfferId, false, null);
        Answered?.Invoke(this, EventArgs.Empty);
    }

    private string TitleFolder => string.Concat(Offer.Title.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();

    /// <summary>The folder a new game of this title goes in under <paramref name="root"/>.</summary>
    public static string FolderFor(string root, string title)
        => System.IO.Path.Combine(root, string.Concat(title.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim());
}
