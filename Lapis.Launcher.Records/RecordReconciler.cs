using Lapis.Launcher.Records.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Records;

/// <summary>Where a provider says a game comes from: a <see cref="SourceBinding"/>'s unique key.</summary>
public readonly record struct BindingKey(string Provider, string Scope, string ExternalKey);

public enum RecordOutcome { Unchanged, Updated, Created, Linked }

/// <param name="Outcome"><see cref="RecordOutcome.Created"/> or <see cref="RecordOutcome.Linked"/> for a new binding, else <see cref="RecordOutcome.Unchanged"/> (until saved).</param>
public sealed record ResolvedRecord(GameRecord Record, SourceBinding Binding, RecordOutcome Outcome);

/// <summary>
/// The rules every <see cref="ILibraryProvider"/> follows to put a game into <c>records.db</c>, so providers
/// differ only in what they read. A provider resolves its game's record (<see cref="ResolveAsync"/>), applies
/// what it knows (the helpers below, and its own fields), then saves (<see cref="SaveAsync"/>), all on one
/// context per game.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A game is found again by its binding, never by title.</item>
/// <item>A new binding with a store identity (<c>steam:</c>, <c>gog:</c>) joins the record holding it, unless
/// that record already has a game from the same provider and scope (two of one source's games can't be one
/// record): then it gets a <c>local:</c> id. Otherwise a new record is made, with a free <c>local:{slug}</c>
/// (<c>-2</c>, <c>-3</c>...) when there's no store identity.</item>
/// <item>A record still on a <c>local:</c> id moves to the store identity once one of its games has it and no
/// other record holds it, keeping the old id as an alias.</item>
/// </list>
/// </remarks>
public static class RecordReconciler
{
    /// <summary>How stale a binding's <see cref="SourceBinding.LastSeenOn"/> may get before it's refreshed.</summary>
    public static readonly TimeSpan LastSeenRefresh = TimeSpan.FromHours(24);

    /// <summary>
    /// Finds or makes the record for <paramref name="key"/>, tracked by <paramref name="context"/> with its
    /// children loaded. A new record takes <paramref name="title"/> and <paramref name="sortTitle"/>; an existing
    /// one's titles are left to the caller.
    /// </summary>
    public static async Task<ResolvedRecord> ResolveAsync(
        LapisRecordsContext context,
        BindingKey key,
        string? title,
        string? sortTitle,
        GameIdentity? storeIdentity,
        DateTime now,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        var desired = storeIdentity?.ToString();

        var binding = await context.SourceBindings.FirstOrDefaultAsync(
            b => b.Provider == key.Provider && b.Scope == key.Scope && b.ExternalKey == key.ExternalKey, cancellationToken);

        var record = binding == null ? null : await LoadAsync(context, binding.GameRecordId, cancellationToken);

        if (record != null)
        {
            if (desired != null
                && desired != record.CanonicalId
                && record.CanonicalId.StartsWith(GameIdentity.Local + ":", StringComparison.Ordinal)
                && await FindHolderAsync(context, desired, cancellationToken) == null)
            {
                logger?.LogInformation("[Records] {OldId} is now {NewId}", record.CanonicalId, desired);
                record.Aliases.Add(new GameIdentityAlias { CanonicalId = record.CanonicalId, RecordedOn = now });
                record.CanonicalId = desired;
            }

            return new ResolvedRecord(record, binding!, RecordOutcome.Unchanged);
        }

        var outcome = RecordOutcome.Created;

        if (desired != null && await FindHolderAsync(context, desired, cancellationToken) is { } holder)
        {
            var sameSource = await context.SourceBindings.AnyAsync(
                b => b.GameRecordId == holder && b.Provider == key.Provider && b.Scope == key.Scope, cancellationToken);

            if (sameSource)
            {
                logger?.LogInformation("[Records] {Title} ({Key}) has {CanonicalId}, which another game from the same source already has; it gets a local id",
                    title, key.ExternalKey, desired);
                desired = null;
            }
            else
            {
                record = await LoadAsync(context, holder, cancellationToken);
                outcome = RecordOutcome.Linked;
            }
        }

        if (record == null)
        {
            record = new GameRecord
            {
                CanonicalId = desired ?? await UniqueLocalIdAsync(context, title, cancellationToken),
                Title = title ?? "",
                SortTitle = sortTitle,
                CreatedOn = now,
                UpdatedOn = now,
            };

            context.GameRecords.Add(record);
        }

        binding = new SourceBinding
        {
            Provider = key.Provider,
            Scope = key.Scope,
            ExternalKey = key.ExternalKey,
            Title = title,
            FirstSeenOn = now,
            LastSeenOn = now,
        };

        record.SourceBindings.Add(binding);

        return new ResolvedRecord(record, binding, outcome);
    }

    /// <summary>Keeps the binding's title and, at most daily, its last-seen time.</summary>
    public static void TouchBinding(SourceBinding binding, string? title, DateTime now)
    {
        SetIfChanged(binding.Title, title, v => binding.Title = v);

        if (now - binding.LastSeenOn > LastSeenRefresh)
            binding.LastSeenOn = now;
    }

    /// <summary>
    /// Makes the base layer follow an install at <paramref name="rootPath"/> (null when not installed): added
    /// when missing; a changed folder or version clears its tree hash. When not installed, the base layer is
    /// removed only if it's still at <paramref name="removeIfAt"/> (the folder this source put there), so one
    /// source never removes another's install.
    /// </summary>
    public static void ApplyBaseLayer(LapisRecordsContext context, GameRecord record, string? rootPath, string? version, string? removeIfAt, DateTime now)
    {
        var baseLayer = record.BaseLayer;

        if (!string.IsNullOrWhiteSpace(rootPath))
        {
            if (baseLayer == null)
            {
                record.Layers.Add(new GameLayer
                {
                    Kind = GameLayerKind.Base,
                    Name = "base",
                    Order = 0,
                    RootPath = rootPath,
                    Version = version,
                    CreatedOn = now,
                    UpdatedOn = now,
                });

                return;
            }

            if (!string.Equals(baseLayer.RootPath, rootPath, StringComparison.Ordinal)
                || !string.Equals(baseLayer.Version, version, StringComparison.Ordinal))
            {
                // Other files, or other versions of them: the old tree hash no longer says anything
                baseLayer.RootPath = rootPath;
                baseLayer.Version = version;
                baseLayer.TreeHash = null;
                baseLayer.HashedOn = null;
                baseLayer.UpdatedOn = now;
            }
        }
        else if (baseLayer != null
                 && removeIfAt != null
                 && string.Equals(baseLayer.RootPath, removeIfAt, StringComparison.Ordinal))
        {
            context.GameLayers.Remove(baseLayer);
            record.Layers.Remove(baseLayer);
        }
    }

    /// <summary>Makes <paramref name="source"/>'s entries in <paramref name="current"/> exactly <paramref name="desired"/>.</summary>
    public static void ReplaceSource<T>(LapisRecordsContext context, ICollection<T> current, IReadOnlyCollection<T> desired, string source) where T : GamePathEntry
    {
        static string Key(GamePathEntry p) => string.Join('\u001f', p.Type, p.Path, p.WorkingDirectory, p.IsRegex, p.Platforms, p.Description);

        foreach (var entry in desired)
            entry.Source = source;

        var existing = current.Where(p => p.Source == source).ToList();
        var wanted = desired.Select(Key).ToHashSet(StringComparer.Ordinal);
        var have = existing.Select(Key).ToHashSet(StringComparer.Ordinal);

        foreach (var stale in existing.Where(p => !wanted.Contains(Key(p))))
        {
            context.Remove(stale);
            current.Remove(stale);
        }

        foreach (var entry in desired.Where(p => have.Add(Key(p))))
            current.Add(entry);
    }

    /// <summary>
    /// Saves the record if anything changed. Returns the game's outcome: the resolution's for a new binding,
    /// else <see cref="RecordOutcome.Updated"/> or <see cref="RecordOutcome.Unchanged"/>.
    /// </summary>
    public static async Task<RecordOutcome> SaveAsync(LapisRecordsContext context, ResolvedRecord resolved, DateTime now, CancellationToken cancellationToken = default)
    {
        if (!context.ChangeTracker.HasChanges())
            return RecordOutcome.Unchanged;

        resolved.Record.UpdatedOn = now;
        await context.SaveChangesAsync(cancellationToken);

        return resolved.Outcome == RecordOutcome.Unchanged ? RecordOutcome.Updated : resolved.Outcome;
    }

    /// <summary>The record that has <paramref name="canonicalId"/>, now or as an alias.</summary>
    public static async Task<Guid?> FindHolderAsync(LapisRecordsContext context, string canonicalId, CancellationToken cancellationToken = default)
        => await context.GameRecords.Where(r => r.CanonicalId == canonicalId).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(cancellationToken)
           ?? await context.GameIdentityAliases.Where(a => a.CanonicalId == canonicalId).Select(a => (Guid?)a.GameRecordId).FirstOrDefaultAsync(cancellationToken);

    /// <summary><c>local:{slug}</c> for <paramref name="title"/>, or the first free <c>-2</c>, <c>-3</c>....</summary>
    public static async Task<string> UniqueLocalIdAsync(LapisRecordsContext context, string? title, CancellationToken cancellationToken = default)
    {
        var baseId = GameIdentity.ForLocal(title ?? "").ToString();
        var candidate = baseId;

        for (var n = 2; await FindHolderAsync(context, candidate, cancellationToken) != null; n++)
            candidate = $"{baseId}-{n}";

        return candidate;
    }

    public static void SetIfChanged<T>(T current, T value, Action<T> set)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
            set(value);
    }

    private static Task<GameRecord> LoadAsync(LapisRecordsContext context, Guid id, CancellationToken cancellationToken)
        => GameRecordStore.WithChildren(context.GameRecords).AsSplitQuery().FirstAsync(r => r.Id == id, cancellationToken);
}
