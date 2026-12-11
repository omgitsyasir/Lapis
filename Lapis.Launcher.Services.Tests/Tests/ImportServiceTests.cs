using Lapis.Launcher.Services.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;
using Manifest = Lapis.SDK.Models.Manifest;

namespace Lapis.Launcher.Services.Tests.Tests;

/// <summary>Library membership on the active server, kept in records.db's server catalog.</summary>
public class ImportServiceTests : IAsyncLifetime
{
    private readonly TestRecords _records = new();

    public Task InitializeAsync() => _records.Records.MigrateAsync();

    public async Task DisposeAsync() => await _records.DisposeAsync();

    // Reconciliation only touches the store; the SDK clients are never called
    private ImportService CreateSubject() => new(NullLogger<ImportService>.Instance, _records.Store, null!, null!, null!, null!, null!, null!);

    private Task<HashSet<Guid>> LibraryAsync() => _records.Store.GetLibraryIdsAsync();

    [Fact]
    public async Task Games_missing_from_the_remote_library_leave_it()
    {
        var keep = await _records.ImportAsync("Half-Life");
        var stale = await _records.ImportAsync("Removed From Depot");

        await CreateSubject().ReconcileLibraryMembershipAsync([keep.Id]);

        (await LibraryAsync()).ShouldBe([keep.Id]);
    }

    [Fact]
    public async Task Games_still_there_stay()
    {
        var first = await _records.ImportAsync("Half-Life");
        var second = await _records.ImportAsync("Quake III Arena");

        await CreateSubject().ReconcileLibraryMembershipAsync([first.Id, second.Id]);

        (await LibraryAsync()).ShouldBe([first.Id, second.Id], ignoreOrder: true);
    }

    [Fact]
    public async Task An_empty_remote_library_is_ignored()
    {
        // An empty list is ambiguous with a server-side failure: the library is left as it is
        var game = await _records.ImportAsync("Half-Life");

        await CreateSubject().ReconcileLibraryMembershipAsync([]);

        (await LibraryAsync()).ShouldBe([game.Id]);
    }

    [Fact]
    public async Task Cached_games_back_in_the_remote_library_rejoin_it_in_the_same_pass()
    {
        // Toggling "Enable User Libraries" off: a game dropped on an earlier import is still cached
        var keep = await _records.ImportAsync("Half-Life");
        var stale = await _records.ImportAsync("Removed From Depot");
        var cachedOnly = await _records.ImportAsync("Quake III Arena", inLibrary: false);

        await CreateSubject().ReconcileLibraryMembershipAsync([keep.Id, cachedOnly.Id]);

        (await LibraryAsync()).ShouldBe([keep.Id, cachedOnly.Id], ignoreOrder: true);
        (await _records.Store.GetAsync(stale.Id))!.InLibrary.ShouldBeFalse();
    }

    [Fact]
    public async Task Remote_games_not_cached_yet_are_left_out()
    {
        var inLibrary = await _records.ImportAsync("Half-Life");

        await CreateSubject().ReconcileLibraryMembershipAsync([inLibrary.Id, Guid.NewGuid()]);

        (await LibraryAsync()).ShouldBe([inLibrary.Id]);
    }

    [Fact]
    public async Task Another_servers_library_is_untouched()
    {
        var other = await _records.ImportAsync("Quake III Arena");

        _records.ServerKey.Current = "http://second-server";
        var own = await _records.ImportAsync("Half-Life");

        await CreateSubject().ReconcileLibraryMembershipAsync([own.Id]);
        (await LibraryAsync()).ShouldBe([own.Id]);

        _records.ServerKey.Current = TestRecords.Server;
        (await LibraryAsync()).ShouldBe([other.Id]);
    }
}
