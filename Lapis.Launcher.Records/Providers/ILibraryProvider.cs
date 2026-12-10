namespace Lapis.Launcher.Records;

/// <summary>
/// A source of games for the library: this machine's folders, a Lapis server, later others. A provider never
/// feeds the library view directly: it reconciles what it finds into <c>records.db</c> (by
/// <see cref="Models.SourceBinding"/>, through <see cref="RecordReconciler"/>), and the library reads the
/// records, so it looks the same whether or not any provider can be reached.
/// </summary>
public interface ILibraryProvider
{
    /// <summary>The <see cref="SourceProviders"/> name its bindings carry.</summary>
    string Provider { get; }

    /// <summary>Which instance of the provider its bindings carry (the device id, a server's key).</summary>
    string Scope { get; }

    string DisplayName { get; }

    LibraryProviderState State { get; }

    /// <summary>Raised when <see cref="State"/> changes, on any thread.</summary>
    event EventHandler? StateChanged;

    LibraryProviderCapabilities Capabilities { get; }

    /// <summary>
    /// Reconciles the provider's games into <c>records.db</c>. Idempotent; never throws for one game (it's
    /// counted in <see cref="LibrarySyncResult.Failed"/>), and returns <see cref="LibrarySyncResult.Empty"/> when
    /// the provider can't be reached.
    /// </summary>
    Task<LibrarySyncResult> SyncAsync(LibrarySyncReason reason, CancellationToken cancellationToken = default);
}

public enum LibraryProviderState
{
    /// <summary>Configured but can't be used now (a server that's offline or signed out, a missing folder).</summary>
    Unavailable,

    /// <summary>Usable, not syncing.</summary>
    Ready,

    Syncing,

    /// <summary>The last sync failed as a whole (logged).</summary>
    Failed,
}

public enum LibrarySyncReason
{
    Startup,
    Install,
    Uninstall,
    SignIn,

    /// <summary>The player asked (Rescan).</summary>
    Manual,

    /// <summary>The provider's settings changed (a folder added, a server switched).</summary>
    SettingsChanged,
}

/// <summary>What a provider's games can do beyond showing in the library.</summary>
[Flags]
public enum LibraryProviderCapabilities
{
    None = 0,
    Launch = 1,
    Install = 2,
    Saves = 4,
    Achievements = 8,

    /// <summary>Has a catalogue of games not yet in the library (the Depot).</summary>
    Catalogue = 16,
}

/// <param name="Seen">Games the provider found.</param>
/// <param name="Created">New records.</param>
/// <param name="Linked">Games bound to a record that already existed (the same canonical id from another source).</param>
/// <param name="Updated">Records changed by a game already bound to them.</param>
/// <param name="Unchanged">Games whose records needed nothing.</param>
/// <param name="Failed">Games that couldn't be reconciled (logged; the others still are).</param>
public sealed record LibrarySyncResult(int Seen, int Created, int Linked, int Updated, int Unchanged, int Failed)
{
    public static readonly LibrarySyncResult Empty = new(0, 0, 0, 0, 0, 0);

    public static LibrarySyncResult operator +(LibrarySyncResult a, LibrarySyncResult b)
        => new(a.Seen + b.Seen, a.Created + b.Created, a.Linked + b.Linked, a.Updated + b.Updated, a.Unchanged + b.Unchanged, a.Failed + b.Failed);

    /// <summary>One game's outcome as a result.</summary>
    public static LibrarySyncResult For(RecordOutcome outcome) => outcome switch
    {
        RecordOutcome.Created => new(1, 1, 0, 0, 0, 0),
        RecordOutcome.Linked => new(1, 0, 1, 0, 0, 0),
        RecordOutcome.Updated => new(1, 0, 0, 1, 0, 0),
        _ => new(1, 0, 0, 0, 1, 0),
    };

    /// <summary>One game that couldn't be reconciled.</summary>
    public static readonly LibrarySyncResult OneFailed = new(1, 0, 0, 0, 0, 1);
}
