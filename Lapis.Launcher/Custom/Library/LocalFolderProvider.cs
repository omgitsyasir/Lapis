using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Custom.Devices;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Models;
using Lapis.SDK.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lapis.Launcher.Custom.Library;

/// <summary>
/// This computer's games: the sub-folders of the install directories and the extra library folders
/// (<see cref="LocalLibrarySettings"/>) that <see cref="LocalFolderScanner"/> recognises, plus plain folders the
/// player confirmed. Always available, server or not. Each folder is bound as
/// (<see cref="SourceProviders.Local"/>, this device's id, <see cref="LocalFolderScanner.FolderKey"/>).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A folder another source already installed (a record's base layer, without this folder's local binding)
/// is left to that source. If this provider bound it first, its binding (and play sessions) move to that record,
/// and its own record goes when nothing else is bound to it.</item>
/// <item>Titles come from the folder only for records nothing but folders are bound to.</item>
/// <item>A folder that's gone while its parent is still there loses its base layer (the record stays); one whose
/// whole drive is missing is left alone. Ignoring a folder unbinds it.</item>
/// </list>
/// </remarks>
public sealed class LocalFolderProvider(
    IDbContextFactory<LapisRecordsContext> contexts,
    LocalLibrarySettings librarySettings,
    ISettingsProvider settings,
    LapisDevice device,
    ILogger<LocalFolderProvider>? logger = null) : ILibraryProvider
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LibraryProviderState _state = LibraryProviderState.Ready;

    public string Provider => SourceProviders.Local;

    public string Scope => device.DeviceId.ToString("D");

    public string DisplayName => "This computer";

    public LibraryProviderCapabilities Capabilities => LibraryProviderCapabilities.Launch | LibraryProviderCapabilities.Saves;

    public LibraryProviderState State => _state;

    public event EventHandler? StateChanged;

    /// <summary>Plain folders from the last sync that might be games, for the player to confirm or ignore.</summary>
    public IReadOnlyList<LocalFolderFinding> Candidates { get; private set; } = [];

    /// <summary>Raised after a sync changes <see cref="Candidates"/>.</summary>
    public event System.Action? CandidatesChanged;

    /// <summary>The folders whose sub-folders are scanned: the install directories, the extra library folders, then the default install folder.</summary>
    public IReadOnlyList<string> Roots()
    {
        var roots = new List<string>();

        try
        {
            roots.AddRange(settings.CurrentValue.Games?.InstallDirectories ?? []);
        }
        catch
        {
            // No settings: just the extra folders
        }

        var state = librarySettings.Current;
        roots.AddRange(state.ExtraRoots);

        if (state.DefaultInstallDirectory is { Length: > 0 } installs)
            roots.Add(installs);

        var distinct = new List<string>();

        foreach (var root in roots.Where(r => !string.IsNullOrWhiteSpace(r)))
            if (!distinct.Any(d => LocalFolderScanner.SameFolder(d, root)))
                distinct.Add(root);

        return distinct;
    }

    public async Task<LibrarySyncResult> SyncAsync(LibrarySyncReason reason, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            SetState(LibraryProviderState.Syncing);

            var result = await SyncCoreAsync(cancellationToken);

            SetState(LibraryProviderState.Ready);
            _logger.LogInformation("[Library] This computer's folders ({Reason}): {Result}", reason, result);

            return result;
        }
        catch (OperationCanceledException)
        {
            SetState(LibraryProviderState.Ready);
            throw;
        }
        catch (Exception ex)
        {
            SetState(LibraryProviderState.Failed);
            _logger.LogError(ex, "[Library] This computer's folders couldn't be scanned ({Reason})", reason);
            return LibrarySyncResult.Empty;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<LibrarySyncResult> SyncCoreAsync(CancellationToken cancellationToken)
    {
        var state = librarySettings.Current;
        var scope = Scope;
        var roots = Roots();

        bool Ignored(string folder) => state.IgnoredFolders.Any(f => LocalFolderScanner.SameFolder(f, folder));
        bool Included(string folder) => state.IncludedFolders.Any(f => LocalFolderScanner.SameFolder(f, folder));

        var findings = new List<LocalFolderFinding>();

        foreach (var root in roots)
            findings.AddRange(await Task.Run(() => LocalFolderScanner.ScanRoot(root), cancellationToken));

        foreach (var folder in state.IncludedFolders)
        {
            if (findings.Any(f => LocalFolderScanner.SameFolder(f.Folder, folder)) || !Directory.Exists(folder))
                continue;

            findings.Add(LocalFolderScanner.Inspect(folder)
                         ?? new LocalFolderFinding(Path.GetFullPath(folder), LocalFolderKind.Plain, Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)), null, [], []));
        }

        findings = findings.Where(f => !Ignored(f.Folder)).ToList();

        var games = findings.Where(f => f.Kind != LocalFolderKind.Plain || Included(f.Folder)).Select(f => WithAcquisition(f, state)).ToList();
        var candidates = findings.Where(f => f.Kind == LocalFolderKind.Plain && !Included(f.Folder)).ToList();

        var result = LibrarySyncResult.Empty;

        foreach (var game in games)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                result += await ReconcileAsync(game, scope, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result += LibrarySyncResult.OneFailed;
                _logger.LogWarning(ex, "[Library] Couldn't record {Folder}", game.Folder);
            }
        }

        await ForgetMissingAsync(scope, games, Ignored, cancellationToken);

        if (!Candidates.Select(c => c.Folder).SequenceEqual(candidates.Select(c => c.Folder), StringComparer.Ordinal))
        {
            Candidates = candidates;
            CandidatesChanged?.Invoke();
        }

        return result;
    }

    private async Task<LibrarySyncResult> ReconcileAsync(LocalFolderFinding game, string scope, CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var now = DateTime.UtcNow;
        var key = LocalFolderScanner.FolderKey(game.Folder);

        var ownerId = await OwnerOfAsync(context, key, cancellationToken);
        var binding = await context.SourceBindings.FirstOrDefaultAsync(b => b.Provider == Provider && b.Scope == scope && b.ExternalKey == key, cancellationToken);

        if (ownerId is { } owner && binding?.GameRecordId != owner)
        {
            if (binding != null)
            {
                await YieldAsync(context, binding, owner, cancellationToken);
                return LibrarySyncResult.For(RecordOutcome.Updated);
            }

            // Another source installed it: theirs
            return LibrarySyncResult.For(RecordOutcome.Unchanged);
        }

        var resolved = await RecordReconciler.ResolveAsync(context, new BindingKey(Provider, scope, key), game.Title, null, game.StoreIdentity, now, _logger, cancellationToken);
        var record = resolved.Record;

        RecordReconciler.TouchBinding(resolved.Binding, game.Title, now);

        if (record.SourceBindings.All(b => b.Provider == SourceProviders.Local))
            RecordReconciler.SetIfChanged(record.Title, game.Title, v => record.Title = v);

        // Keep the base layer's own spelling and version when it's this folder, so its tree hash stands
        var existing = record.BaseLayer;
        var sameFolder = existing != null && LocalFolderScanner.SameFolder(existing.RootPath, game.Folder);

        // A record linked by its store id to another source's install keeps that install as its base
        var othersInstall = existing?.RootPath != null && !sameFolder && record.SourceBindings.Any(b => b.Provider != SourceProviders.Local);

        if (!othersInstall)
            RecordReconciler.ApplyBaseLayer(context, record,
                sameFolder ? existing!.RootPath : game.Folder,
                sameFolder ? existing!.Version : null,
                null, now);

        RecordReconciler.ReplaceSource(context, record.SavePaths, game.SavePaths.Select(Copy<GameSavePath>).ToList(), PathSources.LapisPacker);
        RecordReconciler.ReplaceSource(context, record.ConfigPaths, game.ConfigPaths.Select(Copy<GameConfigPath>).ToList(), PathSources.LapisPacker);

        return LibrarySyncResult.For(await RecordReconciler.SaveAsync(context, resolved, now, cancellationToken));
    }

    /// <summary>
    /// A folder a source put a game into takes the identity that source knew it by when the folder doesn't say
    /// its own (no <c>lapis_manifest.json</c> AppID), and that source's title over one guessed from a plain folder.
    /// </summary>
    internal static LocalFolderFinding WithAcquisition(LocalFolderFinding finding, LocalLibraryState state)
    {
        if (state.AcquisitionOf(finding.Folder) is not { } acquired)
            return finding;

        var identity = finding.StoreIdentity
                       ?? (GameIdentity.TryParse(acquired.CanonicalId, out var parsed) && parsed.Namespace != GameIdentity.Local ? parsed : (GameIdentity?)null);
        var title = finding.Kind == LocalFolderKind.Plain && !string.IsNullOrWhiteSpace(acquired.Title) ? acquired.Title : finding.Title;

        return finding with { StoreIdentity = identity, Title = title };
    }

    /// <summary>The record whose base layer is at this folder and that some other source put there, if any.</summary>
    private static async Task<Guid?> OwnerOfAsync(LapisRecordsContext context, string folderKey, CancellationToken cancellationToken)
    {
        var bases = await context.GameLayers
            .Where(l => l.Kind == GameLayerKind.Base && l.RootPath != null)
            .Select(l => new { l.GameRecordId, l.RootPath })
            .ToListAsync(cancellationToken);

        foreach (var layer in bases.Where(l => LocalFolderScanner.FolderKey(l.RootPath!) == folderKey))
        {
            var otherSource = await context.SourceBindings.AnyAsync(b => b.GameRecordId == layer.GameRecordId && b.Provider != SourceProviders.Local, cancellationToken);

            if (otherSource)
                return layer.GameRecordId;
        }

        return null;
    }

    /// <summary>Moves a folder's binding and play sessions to the record another source installed it as.</summary>
    private async Task YieldAsync(LapisRecordsContext context, SourceBinding binding, Guid owner, CancellationToken cancellationToken)
    {
        var ours = binding.GameRecordId;

        binding.GameRecordId = owner;

        foreach (var session in await context.LocalPlaySessions.Where(s => s.GameRecordId == ours).ToListAsync(cancellationToken))
            session.GameRecordId = owner;

        await context.SaveChangesAsync(cancellationToken);

        if (!await context.SourceBindings.AnyAsync(b => b.GameRecordId == ours, cancellationToken)
            && await context.GameRecords.FirstOrDefaultAsync(r => r.Id == ours, cancellationToken) is { } orphan)
        {
            context.GameRecords.Remove(orphan);
            await context.SaveChangesAsync(cancellationToken);
        }

        _logger.LogInformation("[Library] {Folder} is another source's install; its record follows that one", binding.ExternalKey);
    }

    /// <summary>
    /// Folders bound before that aren't games now: ignored ones are unbound; gone ones (parent still there) lose
    /// their base layer, for records only folders are bound to.
    /// </summary>
    private async Task ForgetMissingAsync(string scope, IReadOnlyList<LocalFolderFinding> games, Func<string, bool> ignored, CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);

        var found = games.Select(g => LocalFolderScanner.FolderKey(g.Folder)).ToHashSet(StringComparer.Ordinal);
        var bindings = await context.SourceBindings.Where(b => b.Provider == Provider && b.Scope == scope).ToListAsync(cancellationToken);

        foreach (var binding in bindings.Where(b => !found.Contains(b.ExternalKey)))
        {
            var record = await GameRecordStore.WithChildren(context.GameRecords).FirstOrDefaultAsync(r => r.Id == binding.GameRecordId, cancellationToken);

            if (record == null)
                continue;

            var folder = record.BaseLayer?.RootPath is { } root && LocalFolderScanner.FolderKey(root) == binding.ExternalKey ? root : null;

            if (folder != null && ignored(folder))
            {
                context.SourceBindings.Remove(binding);
                record.SourceBindings.Remove(binding);

                if (record.SourceBindings.Count == 0 && !await context.LocalPlaySessions.AnyAsync(s => s.GameRecordId == record.Id, cancellationToken))
                    context.GameRecords.Remove(record);
                else if (record.SourceBindings.All(b => b.Provider == SourceProviders.Local))
                    RecordReconciler.ApplyBaseLayer(context, record, null, null, folder, DateTime.UtcNow);

                continue;
            }

            if (folder == null || Directory.Exists(folder) || record.SourceBindings.Any(b => b.Provider != SourceProviders.Local))
                continue;

            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder));

            if (parent != null && Directory.Exists(parent))
                RecordReconciler.ApplyBaseLayer(context, record, null, null, folder, DateTime.UtcNow);
        }

        if (context.ChangeTracker.HasChanges())
            await context.SaveChangesAsync(cancellationToken);
    }

    private static T Copy<T>(GamePathEntry entry) where T : GamePathEntry, new() => new()
    {
        Path = entry.Path,
        Type = entry.Type,
        WorkingDirectory = entry.WorkingDirectory,
        IsRegex = entry.IsRegex,
        Platforms = entry.Platforms,
        Description = entry.Description,
    };

    private void SetState(LibraryProviderState state)
    {
        if (_state == state)
            return;

        _state = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
