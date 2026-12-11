using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Records.Models;
using Microsoft.EntityFrameworkCore;

namespace Lapis.Launcher.Records;

/// <summary><see cref="ITransferJobStore"/> over records.db's <c>TransferJobs</c>.</summary>
public sealed class TransferJobStore(IDbContextFactory<LapisRecordsContext> contexts, GameRecordStore? records = null) : ITransferJobStore
{
    /// <summary>A context on records.db, migrated first (a job may be kept before anything else opened it).</summary>
    private async Task<LapisRecordsContext> OpenAsync(CancellationToken cancellationToken)
    {
        if (records is { IsMigrated: false })
            await records.MigrateAsync(cancellationToken).ConfigureAwait(false);

        return await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TransferJob>> ListAsync(int max = 50, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var rows = await context.TransferJobs.AsNoTracking()
            .OrderByDescending(j => j.CreatedOn)
            .Take(Math.Max(1, max))
            .ToListAsync(cancellationToken);

        return rows.Select(ToJob).ToList();
    }

    public async Task<IReadOnlyList<TransferJob>> ListAsync(TransferKind kind, int max = 50, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var name = kind.ToString();
        var rows = await context.TransferJobs.AsNoTracking()
            .Where(j => j.Kind == name)
            .OrderByDescending(j => j.CreatedOn)
            .Take(Math.Max(1, max))
            .ToListAsync(cancellationToken);

        return rows.Select(ToJob).ToList();
    }

    public async Task ReplaceAsync(TransferKind kind, IReadOnlyList<TransferJob> jobs, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var name = kind.ToString();
        var rows = await context.TransferJobs.Where(j => j.Kind == name).ToListAsync(cancellationToken);
        var kept = new HashSet<Guid>();

        foreach (var job in jobs)
        {
            var id = job.Id == Guid.Empty ? Guid.NewGuid() : job.Id;
            var row = rows.FirstOrDefault(r => r.Id == id);

            if (row == null)
            {
                row = new TransferJobEntry { Id = id };
                context.TransferJobs.Add(row);
            }

            Apply(row, job with { Id = id, Kind = kind });
            kept.Add(id);
        }

        context.TransferJobs.RemoveRange(rows.Where(r => !kept.Contains(r.Id)));

        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<TransferJob?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var row = await context.TransferJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id, cancellationToken);

        return row == null ? null : ToJob(row);
    }

    public async Task SaveAsync(TransferJob job, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var row = await context.TransferJobs.FirstOrDefaultAsync(j => j.Id == job.Id, cancellationToken);

        if (row == null)
            context.TransferJobs.Add(row = new TransferJobEntry { Id = job.Id == Guid.Empty ? Guid.NewGuid() : job.Id });

        Apply(row, job);

        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var row = await context.TransferJobs.FirstOrDefaultAsync(j => j.Id == id, cancellationToken);

        if (row == null)
            return false;

        context.TransferJobs.Remove(row);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<int> PruneAsync(int keep, CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var active = new[] { nameof(TransferStatus.Queued), nameof(TransferStatus.Running), nameof(TransferStatus.Paused) };

        var stale = await context.TransferJobs
            .Where(j => !active.Contains(j.Status))
            .OrderByDescending(j => j.CreatedOn)
            .Skip(Math.Max(0, keep))
            .ToListAsync(cancellationToken);

        context.TransferJobs.RemoveRange(stale);
        await context.SaveChangesAsync(cancellationToken);

        return stale.Count;
    }

    public async Task<int> MarkInterruptedAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await OpenAsync(cancellationToken);

        var active = new[] { nameof(TransferStatus.Queued), nameof(TransferStatus.Running), nameof(TransferStatus.Paused) };
        var rows = await context.TransferJobs.Where(j => active.Contains(j.Status)).ToListAsync(cancellationToken);
        var now = DateTime.UtcNow;

        foreach (var row in rows)
            Apply(row, ToJob(row).AfterRestart(now));

        await context.SaveChangesAsync(cancellationToken);
        return rows.Count;
    }

    public static TransferJob ToJob(TransferJobEntry row)
    {
        CatalogKey.TryParse(row.CatalogKey, out var key);

        return new TransferJob
        {
            Id = row.Id,
            Kind = Enum.TryParse<TransferKind>(row.Kind, out var kind) ? kind : TransferKind.ToolRun,
            Status = Enum.TryParse<TransferStatus>(row.Status, out var status) ? status : TransferStatus.Interrupted,
            CatalogKey = key,
            RecordId = row.GameRecordId,
            Title = row.Title,
            SourceKind = Enum.TryParse<GameSourceKind>(row.SourceKind, out var source) ? source : GameSourceKind.Depot,
            DriverKey = row.DriverKey,
            SourceLabel = row.SourceLabel,
            Destination = row.Destination,
            Steps = row.Steps,
            BytesDone = row.BytesDone,
            BytesTotal = row.BytesTotal,
            Progress = row.Progress,
            BytesPerSecond = row.BytesPerSecond,
            LogTail = row.LogTail,
            Error = row.Error,
            DriverState = row.DriverState,
            RecordCreated = row.RecordCreated,
            PreviousState = Enum.TryParse<GameState>(row.PreviousState, out var previous) ? previous : null,
            Attempt = row.Attempt,
            CreatedOn = row.CreatedOn,
            StartedOn = row.StartedOn,
            EndedOn = row.EndedOn,
            UpdatedOn = row.UpdatedOn,
        };
    }

    private static void Apply(TransferJobEntry row, TransferJob job)
    {
        row.Kind = job.Kind.ToString();
        row.Status = job.Status.ToString();
        row.CatalogKey = job.CatalogKey.IsEmpty ? null : job.CatalogKey.ToString();
        row.GameRecordId = job.RecordId;
        row.Title = job.Title;
        row.SourceKind = job.SourceKind.ToString();
        row.DriverKey = job.DriverKey;
        row.SourceLabel = job.SourceLabel;
        row.Destination = job.Destination;
        row.Steps = job.Steps.ToList();
        row.BytesDone = job.BytesDone;
        row.BytesTotal = job.BytesTotal;
        row.Progress = job.Progress;
        row.BytesPerSecond = job.BytesPerSecond;
        row.LogTail = job.LogTail.ToList();
        row.Error = job.Error;
        row.DriverState = job.DriverState;
        row.RecordCreated = job.RecordCreated;
        row.PreviousState = job.PreviousState?.ToString();
        row.Attempt = job.Attempt;
        row.CreatedOn = job.CreatedOn == default ? DateTime.UtcNow : job.CreatedOn;
        row.StartedOn = job.StartedOn;
        row.EndedOn = job.EndedOn;
        row.UpdatedOn = job.UpdatedOn == default ? DateTime.UtcNow : job.UpdatedOn;
    }
}
