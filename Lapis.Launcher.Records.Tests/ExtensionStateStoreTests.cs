using Lapis.Launcher.Core.Extensions;
using Shouldly;

namespace Lapis.Launcher.Records.Tests;

/// <summary>Installed extensions, per-version approvals and trusted publishers persist in records.db.</summary>
public class ExtensionStateStoreTests : IAsyncLifetime
{
    private readonly RecordsFixture _fixture = new();
    private ExtensionStateStore _store = null!;

    public async Task InitializeAsync()
    {
        await _fixture.Store.MigrateAsync();
        _store = new ExtensionStateStore(_fixture.Contexts);
    }

    public async Task DisposeAsync() => await _fixture.DisposeAsync();

    [Fact]
    public async Task Installed_extensions_round_trip_and_are_replaced_by_id()
    {
        var first = new InstalledExtension("acme.gbe", "1.0.0", ExtensionKind.Overlay, "Acme GBE", true, true, "C:/x", "p2p", "KEY", DateTime.UtcNow);
        await _store.SaveInstalledAsync(first);
        await _store.SaveInstalledAsync(first with { Version = "1.1.0", Enabled = false });

        var list = await _store.ListInstalledAsync();

        list.Count.ShouldBe(1);
        list[0].Version.ShouldBe("1.1.0");
        list[0].Enabled.ShouldBeFalse();
        list[0].Kind.ShouldBe(ExtensionKind.Overlay);

        (await _store.RemoveInstalledAsync("acme.gbe")).ShouldBeTrue();
        (await _store.ListInstalledAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Approvals_are_per_version_and_revocable()
    {
        await _store.ApproveAsync("acme.gbe", "1.0.0", "KEY");
        await _store.ApproveAsync("acme.gbe", "1.0.0", "KEY");

        (await _store.ApprovedVersionsAsync()).ShouldBe(["acme.gbe@1.0.0"]);

        (await _store.RevokeApprovalAsync("acme.gbe", "1.0.0")).ShouldBeTrue();
        (await _store.ApprovedVersionsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Trusted_publishers_persist()
    {
        await _store.TrustPublisherAsync("KEY", "Acme");

        (await _store.TrustedPublishersAsync()).Select(p => p.Name).ShouldBe(["Acme"]);
        (await _store.UntrustPublisherAsync("KEY")).ShouldBeTrue();
        (await _store.TrustedPublishersAsync()).ShouldBeEmpty();
    }
}
