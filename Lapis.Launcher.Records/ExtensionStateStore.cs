using Lapis.Launcher.Core.Extensions;
using Lapis.Launcher.Records.Models;
using Microsoft.EntityFrameworkCore;

namespace Lapis.Launcher.Records;

/// <summary><see cref="IExtensionStateStore"/> over records.db: installed extensions, per-version approvals and trusted publishers.</summary>
public sealed class ExtensionStateStore(IDbContextFactory<LapisRecordsContext> contexts, GameRecordStore? records = null) : IExtensionStateStore
{
    private async Task<LapisRecordsContext> OpenAsync(CancellationToken ct)
    {
        if (records is { IsMigrated: false })
            await records.MigrateAsync(ct).ConfigureAwait(false);

        return await contexts.CreateDbContextAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<InstalledExtension>> ListInstalledAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var rows = await db.Extensions.AsNoTracking().OrderBy(e => e.DisplayName).ToListAsync(cancellationToken);

        return rows.Select(r => new InstalledExtension(
            r.Id, r.Version, Enum.TryParse<ExtensionKind>(r.Kind, true, out var kind) ? kind : ExtensionKind.Preset,
            r.DisplayName, r.Enabled, r.IsExecutable, r.Folder, r.SourceKey, r.PublisherKey, DateTime.SpecifyKind(r.InstalledOn, DateTimeKind.Utc))).ToList();
    }

    public async Task SaveInstalledAsync(InstalledExtension e, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var row = await db.Extensions.FirstOrDefaultAsync(x => x.Id == e.Id, cancellationToken);

        if (row == null)
            db.Extensions.Add(row = new InstalledExtensionEntry { Id = e.Id });

        row.Version = e.Version;
        row.Kind = e.Kind.ToString();
        row.DisplayName = e.DisplayName;
        row.Enabled = e.Enabled;
        row.IsExecutable = e.IsExecutable;
        row.Folder = e.Folder;
        row.SourceKey = e.SourceKey;
        row.PublisherKey = e.PublisherKey;
        row.InstalledOn = e.InstalledOn;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> RemoveInstalledAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.Extensions.Where(x => x.Id == id).ExecuteDeleteAsync(cancellationToken) > 0;
    }

    public async Task<IReadOnlySet<string>> ApprovedVersionsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return (await db.ExtensionApprovals.AsNoTracking().Select(a => a.ApprovalKey).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
    }

    public async Task ApproveAsync(string id, string version, string publisherKey, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var key = $"{id}@{version}";

        if (!await db.ExtensionApprovals.AnyAsync(a => a.ApprovalKey == key, cancellationToken))
        {
            db.ExtensionApprovals.Add(new ExtensionApprovalEntry { ApprovalKey = key, PublisherKey = publisherKey, ApprovedOn = DateTime.UtcNow });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<bool> RevokeApprovalAsync(string id, string version, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var key = $"{id}@{version}";
        return await db.ExtensionApprovals.Where(a => a.ApprovalKey == key).ExecuteDeleteAsync(cancellationToken) > 0;
    }

    public async Task<IReadOnlyList<TrustedPublisher>> TrustedPublishersAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return (await db.TrustedPublishers.AsNoTracking().ToListAsync(cancellationToken))
            .Select(p => new TrustedPublisher(p.Key, p.Name, DateTime.SpecifyKind(p.AddedOn, DateTimeKind.Utc))).ToList();
    }

    public async Task TrustPublisherAsync(string key, string name, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);

        if (!await db.TrustedPublishers.AnyAsync(p => p.Key == key, cancellationToken))
        {
            db.TrustedPublishers.Add(new TrustedPublisherEntry { Key = key, Name = name, AddedOn = DateTime.UtcNow });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<bool> UntrustPublisherAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.TrustedPublishers.Where(p => p.Key == key).ExecuteDeleteAsync(cancellationToken) > 0;
    }
}
