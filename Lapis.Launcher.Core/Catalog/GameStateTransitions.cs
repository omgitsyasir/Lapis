namespace Lapis.Launcher.Core.Catalog;

/// <summary>
/// Which <see cref="GameState"/> may follow which. A game's state changes only through the transfer queue, the
/// post-acquisition pipeline, the library sync and the launch flow; each asks here, so a transfer can't mark a
/// running game <c>Queued</c> and a download can't make a game <c>Running</c>.
/// </summary>
public static class GameStateTransitions
{
    private static readonly IReadOnlyDictionary<GameState, GameState[]> Allowed = new Dictionary<GameState, GameState[]>
    {
        [GameState.Catalog] = [GameState.Available, GameState.Queued, GameState.Staged, GameState.Installed],
        [GameState.Available] = [GameState.Catalog, GameState.Queued, GameState.Staged, GameState.Installed],
        [GameState.Queued] = [GameState.Transferring, GameState.Available, GameState.Catalog, GameState.Broken],
        [GameState.Transferring] = [GameState.Queued, GameState.Staged, GameState.Installed, GameState.Available, GameState.Catalog, GameState.Broken],
        [GameState.Staged] = [GameState.Installed, GameState.Broken, GameState.Queued, GameState.Available, GameState.Catalog],
        [GameState.Installed] = [GameState.Running, GameState.Staged, GameState.Broken, GameState.Queued, GameState.Available, GameState.Catalog],
        [GameState.Running] = [GameState.Installed, GameState.Broken],
        [GameState.Broken] = [GameState.Staged, GameState.Installed, GameState.Queued, GameState.Available, GameState.Catalog],
    };

    /// <summary>Whether a game in <paramref name="from"/> may move to <paramref name="to"/> (staying put is always fine).</summary>
    public static bool IsAllowed(GameState from, GameState to) => from == to || Allowed[from].Contains(to);

    /// <summary>Why <paramref name="from"/> can't become <paramref name="to"/>, in words for a log or an error.</summary>
    public static string Describe(GameState from, GameState to) => $"A game that is {from} can't become {to}.";
}
