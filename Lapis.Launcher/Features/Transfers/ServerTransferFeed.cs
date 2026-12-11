using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.ViewModels;
using Lapis.SDK.Enums;

namespace Lapis.Launcher.Features.Transfers;

/// <summary>
/// The server's own install queue (<see cref="DownloadQueueViewModel"/>, the engine behind server installs) as
/// transfer cards, so a server download looks and acts like every other transfer.
/// </summary>
public sealed class ServerTransferFeed : IExternalTransferFeed
{
    private readonly DownloadQueueViewModel _queue;
    private readonly Func<Guid, string?, Task>? _openLibrary;

    public ServerTransferFeed(DownloadQueueViewModel queue, Func<Guid, string?, Task>? openLibrary = null)
    {
        _queue = queue;
        _openLibrary = openLibrary;
        _queue.QueueItems.CollectionChanged += OnCollectionChanged;

        foreach (var item in _queue.QueueItems)
            item.PropertyChanged += OnItemChanged;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<TransferCardViewModel> Snapshot() => _queue.QueueItems.Select(CardFor).ToList();

    private TransferCardViewModel CardFor(InstallQueueItemViewModel item)
    {
        var card = new TransferCardViewModel(item.Id, item.Title)
        {
            StopAction = () => Run(_queue.CancelCommand, item),
            DiscardAction = () => Run(_queue.RemoveCommand, item),
            OpenAction = () => _openLibrary?.Invoke(item.Id, item.Title) ?? Task.CompletedTask,
        };
        card.CoverPath = item.CoverPath;
        card.SourceLabel = "Server";
        card.SourceKind = GameSourceKind.Server;
        card.Status = StatusOf(item.Status);
        card.Step = item.StatusText;
        card.Progress = item.TotalBytes > 0 ? Math.Clamp(item.Progress, 0, 1) : null;
        card.DetailText = item.ProgressText;
        card.SpeedText = item.SpeedText;
        card.CanOpen = item.IsCompleted;
        card.ErrorText = item.IsFailed ? item.StatusText : null;
        card.CanResume = false;
        return card;
    }

    public static TransferStatus StatusOf(InstallStatus status) => status switch
    {
        InstallStatus.Queued => TransferStatus.Queued,
        InstallStatus.Complete => TransferStatus.Completed,
        InstallStatus.Failed => TransferStatus.Failed,
        InstallStatus.Canceled => TransferStatus.Cancelled,
        _ => TransferStatus.Running,
    };

    private static Task Run(System.Windows.Input.ICommand command, object parameter)
    {
        if (command.CanExecute(parameter))
            command.Execute(parameter);

        return Task.CompletedTask;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null)
            foreach (InstallQueueItemViewModel item in e.NewItems)
                item.PropertyChanged += OnItemChanged;

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(InstallQueueItemViewModel.Status) or nameof(InstallQueueItemViewModel.Progress))
            Changed?.Invoke(this, EventArgs.Empty);
    }
}
