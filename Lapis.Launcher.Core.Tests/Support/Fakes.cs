using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Acquisition.Pipeline;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Install;
using Lapis.Launcher.Core.Overlays;

namespace Lapis.Launcher.Core.Tests.Support;

/// <summary>An in-memory <see cref="ITransferJobStore"/>.</summary>
public sealed class MemoryJobStore : ITransferJobStore
{
    public Dictionary<Guid, TransferJob> Jobs { get; } = new();

    public Task ReplaceAsync(TransferKind kind, IReadOnlyList<TransferJob> jobs, CancellationToken cancellationToken = default)
    {
        lock (Jobs)
        {
            foreach (var id in Jobs.Values.Where(j => j.Kind == kind).Select(j => j.Id).ToList())
                Jobs.Remove(id);

            foreach (var job in jobs)
                Jobs[job.Id] = job;
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<TransferJob>> ListAsync(TransferKind kind, int max = 50, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<TransferJob>>(Snapshot().Where(j => j.Kind == kind).Take(max).ToList());

    public Task<IReadOnlyList<TransferJob>> ListAsync(int max = 50, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<TransferJob>>(Snapshot().Take(max).ToList());

    public Task<TransferJob?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        lock (Jobs)
            return Task.FromResult(Jobs.GetValueOrDefault(id));
    }

    public Task SaveAsync(TransferJob job, CancellationToken cancellationToken = default)
    {
        lock (Jobs)
            Jobs[job.Id] = job;

        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        lock (Jobs)
            return Task.FromResult(Jobs.Remove(id));
    }

    public Task<int> PruneAsync(int keep, CancellationToken cancellationToken = default) => Task.FromResult(0);

    public Task<int> MarkInterruptedAsync(CancellationToken cancellationToken = default)
    {
        lock (Jobs)
        {
            var active = Jobs.Values.Where(j => j.IsActive).ToList();

            foreach (var job in active)
                Jobs[job.Id] = job with { Status = TransferStatus.Interrupted };

            return Task.FromResult(active.Count);
        }
    }

    private List<TransferJob> Snapshot()
    {
        lock (Jobs)
            return Jobs.Values.OrderByDescending(j => j.CreatedOn).ToList();
    }
}

/// <summary>Records, catalog and metadata in memory, with the state machine of the real registrar.</summary>
public sealed class MemoryLibrary : ICatalogService, IGameRecordRegistrar, IGameMetadataStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, GameEntity> _games = new();

    public Dictionary<Guid, Dictionary<string, OverlayLayerRecord>> Layers { get; } = new();

    public List<(Guid Id, GameState State)> Transitions { get; } = [];

    public List<(string Hash, Guid Id)> TreeHashes { get; } = [];

    public IReadOnlyList<GameEntity> All
    {
        get
        {
            lock (_gate)
                return _games.Values.ToList();
        }
    }

    public GameEntity? ByKey(CatalogKey key) => All.FirstOrDefault(g => g.CatalogKey == key);

    /// <summary>Adds a record as it would be after an install.</summary>
    public GameEntity Add(CatalogKey key, string title, GameState state, string? directory = null, string? executable = null, ProtectionInfo? protection = null)
    {
        var game = new GameEntity
        {
            Id = Guid.NewGuid(),
            CatalogKey = key,
            Title = title,
            State = state,
            HasRecord = true,
            Install = directory == null ? null : new InstallInfo(directory, ExecutablePath: executable),
            Metadata = protection == null ? GameMetadata.Empty : GameMetadata.Empty with { Protection = protection },
        };

        lock (_gate)
            _games[game.Id] = game;

        return game;
    }

    public GameEntity Get(Guid id)
    {
        lock (_gate)
            return _games[id];
    }

    public bool Has(Guid id)
    {
        lock (_gate)
            return _games.ContainsKey(id);
    }

    // ICatalogService

    public event EventHandler? Changed
    {
        add { }
        remove { }
    }

    public Task<IReadOnlyList<GameEntity>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<GameEntity>>(All);

    public Task<GameEntity?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult(_games.GetValueOrDefault(id));
    }

    public Task<GameEntity?> ResolveAsync(CatalogKey key, CancellationToken cancellationToken = default) => Task.FromResult(ByKey(key));

    public Task<GameEntity?> FindBySourceAsync(string driverKey, string scope, string externalKey, CancellationToken cancellationToken = default)
        => Task.FromResult<GameEntity?>(null);

    public GameCapabilities CapabilitiesOf(GameEntity game) => GameCapabilities.None;

    // IGameRecordRegistrar

    public Task<EnsuredRecord> EnsureRecordAsync(RecordSeed seed, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var existing = _games.Values.FirstOrDefault(g => g.CatalogKey == seed.Key);

            if (existing != null)
            {
                if (!existing.Sources.Any(s => s.DriverKey == seed.Source.DriverKey))
                    _games[existing.Id] = existing = existing with { Sources = [.. existing.Sources, seed.Source] };

                return Task.FromResult(new EnsuredRecord(existing, false));
            }

            var game = new GameEntity
            {
                Id = Guid.NewGuid(),
                CatalogKey = seed.Key,
                Title = seed.Title,
                State = GameState.Catalog,
                HasRecord = true,
                Sources = [seed.Source],
                Metadata = seed.Metadata ?? GameMetadata.Empty,
            };

            _games[game.Id] = game;
            return Task.FromResult(new EnsuredRecord(game, true));
        }
    }

    public Task<StateChange> SetStateAsync(Guid recordId, GameState state, string? detail = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var game = _games[recordId];

            if (!GameStateTransitions.IsAllowed(game.State, state))
                return Task.FromResult(new StateChange(false, game.State, state, GameStateTransitions.Describe(game.State, state)));

            _games[recordId] = game with { State = state, StateDetail = detail };

            if (game.State != state)
                Transitions.Add((recordId, state));

            return Task.FromResult(new StateChange(true, game.State, state));
        }
    }

    public Task RegisterInstallAsync(Guid recordId, InstallRegistration registration, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            _games[recordId] = _games[recordId] with { Install = new InstallInfo(registration.Directory, registration.Version, registration.InstalledOn, null, registration.ExecutablePath) };

        return Task.CompletedTask;
    }

    public Task SetExecutableAsync(Guid recordId, string? executablePath, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var game = _games[recordId];
            _games[recordId] = game with { Install = game.Install == null ? null : game.Install with { ExecutablePath = executablePath } };
        }

        return Task.CompletedTask;
    }

    public Task<bool> SetBaseTreeHashAsync(Guid recordId, string root, string treeHash, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var game = _games[recordId];

            if (game.Install == null)
                return Task.FromResult(false);

            _games[recordId] = game with { Install = game.Install with { TreeHash = treeHash } };
            TreeHashes.Add((treeHash, recordId));
            return Task.FromResult(true);
        }
    }

    public Task SetOverlayLayerAsync(Guid recordId, string provider, OverlayLayerRecord? layer, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!Layers.TryGetValue(recordId, out var layers))
                Layers[recordId] = layers = new();

            if (layer == null)
                layers.Remove(provider);
            else
                layers[provider] = layer;
        }

        return Task.CompletedTask;
    }

    public Task<GameState> RevertAsync(Guid recordId, bool deleteIfEmpty, GameState? restoreTo = null, string? detail = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var game = _games[recordId];

            if (deleteIfEmpty && game.Install == null && !game.HasSource(GameSourceKind.Server))
            {
                _games.Remove(recordId);
                return Task.FromResult(GameState.Catalog);
            }

            var state = restoreTo ?? (game.Install != null ? GameState.Staged : GameState.Catalog);
            _games[recordId] = game with { State = state, StateDetail = detail };
            Transitions.Add((recordId, state));
            return Task.FromResult(state);
        }
    }

    public Task<int> RecoverInterruptedAsync(IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken = default)
    {
        var count = 0;

        lock (_gate)
        {
            foreach (var id in recordIds)
            {
                if (_games.TryGetValue(id, out var game) && game.State == GameState.Transferring)
                {
                    _games[id] = game with { State = GameState.Queued };
                    count++;
                }
            }
        }

        return Task.FromResult(count);
    }

    // IGameMetadataStore

    public Task<bool> SaveAsync(Guid recordId, GameMetadata metadata, IReadOnlyList<ArtworkImage> artwork, bool replace = false, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            _games[recordId] = _games[recordId] with { Metadata = metadata };

        return Task.FromResult(true);
    }

    public Task<GameMetadata?> GetMetadataAsync(Guid recordId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult<GameMetadata?>(_games[recordId].Metadata);
    }

    public Task<ArtworkSet> GetArtworkAsync(Guid recordId, CancellationToken cancellationToken = default) => Task.FromResult(ArtworkSet.Empty);
}

/// <summary>A driver whose behaviour the test sets; <see cref="Calls"/> says what it saw.</summary>
public sealed class FakeDriver(MemoryLibrary? library = null, string key = "fake") : IAcquisitionDriver
{
    public string Key => key;

    public string DisplayName => "Fake";

    public GameSourceKind SourceKind => GameSourceKind.Depot;

    public Func<TransferJob, ITransferProgress, CancellationToken, Task<TransferJob>>? Behaviour { get; set; }

    /// <summary>What the library and the job looked like when the driver was called.</summary>
    public List<(TransferJob Job, GameEntity? Record)> Calls { get; } = [];

    public Task<bool> CanAcquireAsync(GameEntity game, CancellationToken cancellationToken = default) => Task.FromResult(true);

    public async Task<TransferJob> AcquireAsync(TransferJob job, ITransferProgress progress, CancellationToken cancellationToken)
    {
        lock (Calls)
            Calls.Add((job, job.RecordId is { } id && library != null && library.Has(id) ? library.Get(id) : null));

        if (Behaviour != null)
            return await Behaviour(job, progress, cancellationToken);

        Directory.CreateDirectory(job.Destination!);
        File.WriteAllBytes(Path.Combine(job.Destination!, "game.exe"), Pe());
        return job with { Status = TransferStatus.Completed, Progress = 1 };
    }

    /// <summary>The first bytes of a Windows program.</summary>
    public static byte[] Pe() => [.. "MZ"u8.ToArray(), .. new byte[512]];
}

public sealed class FakeHasher : ITreeHasher
{
    public int Calls { get; private set; }

    public Task<TreeHashSummary> HashAsync(string root, bool writeTreeFile, CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult(new TreeHashSummary("tree:blake3:" + new string('a', 64), 1, 1));
    }
}

/// <summary>An overlay provider that counts what it's asked and writes one marker file.</summary>
public sealed class FakeOverlayProvider(bool configured = true, OverlaySafety safety = OverlaySafety.Automatic) : IOverlayProvider
{
    public string Key => "fake-overlay";

    public string DisplayName => "Fake overlay";

    public bool IsConfigured => configured;

    public int Plans { get; private set; }

    public int Applies { get; private set; }

    public int Removes { get; private set; }

    public Task<OverlayPlan> PlanAsync(GameEntity game, GameRuntimeProfile profile, CancellationToken cancellationToken = default)
    {
        Plans++;
        return Task.FromResult(new OverlayPlan(Key, safety, "fake", [new OverlayFileChange("steam_settings/x.ini", false)]));
    }

    public Task<OverlayResult> ApplyAsync(GameEntity game, OverlayPlan plan, CancellationToken cancellationToken = default)
    {
        Applies++;
        var folder = Path.Combine(game.Install!.Directory, "steam_settings");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "x.ini"), "x");
        return Task.FromResult(new OverlayResult(true, OverlayTreeHash: "overlay:sha256:fake"));
    }

    public Task<OverlayResult> RemoveAsync(GameEntity game, CancellationToken cancellationToken = default)
    {
        Removes++;
        return Task.FromResult(new OverlayResult(true));
    }

    /// <summary>The overlay the provider says is on the game.</summary>
    public OverlayManifest? Present { get; set; }

    public OverlayManifest? Current(GameEntity game) => Present;
}

/// <summary>A scratch folder for a test.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lapis-core-" + Guid.NewGuid().ToString("N")[..10]);

    public TempFolder() => Directory.CreateDirectory(Path);

    public string File(string relative, byte[]? content = null)
    {
        var full = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllBytes(full, content ?? [1, 2, 3]);
        return full;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, true);
        }
        catch (IOException)
        {
        }
    }
}
