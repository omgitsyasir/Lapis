using Lapis.Launcher.Core.Extensions;
using Lapis.Launcher.Core.Overlays;
using Lapis.Launcher.Drivers.Extensions;
using Shouldly;

namespace Lapis.Launcher.Drivers.Tests;

internal sealed class Blake3FileHasher : IFileHasher
{
    public async Task<(string Blake3, long Size)> HashFileAsync(string path, CancellationToken cancellationToken = default)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        return (Convert.ToHexStringLower(Blake3.Hasher.Hash(bytes).AsSpan()), bytes.LongLength);
    }
}

internal sealed class MemoryExtensionStore : IExtensionStateStore
{
    public Dictionary<string, InstalledExtension> Installed { get; } = [];
    public HashSet<string> Approved { get; } = [];
    public Dictionary<string, string> Publishers { get; } = [];

    public Task<IReadOnlyList<InstalledExtension>> ListInstalledAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<InstalledExtension>>(Installed.Values.ToList());
    public Task SaveInstalledAsync(InstalledExtension e, CancellationToken ct = default) { Installed[e.Id] = e; return Task.CompletedTask; }
    public Task<bool> RemoveInstalledAsync(string id, CancellationToken ct = default) => Task.FromResult(Installed.Remove(id));
    public Task<IReadOnlySet<string>> ApprovedVersionsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlySet<string>>(Approved.ToHashSet());
    public Task ApproveAsync(string id, string version, string publisherKey, CancellationToken ct = default) { Approved.Add($"{id}@{version}"); return Task.CompletedTask; }
    public Task<bool> RevokeApprovalAsync(string id, string version, CancellationToken ct = default) => Task.FromResult(Approved.Remove($"{id}@{version}"));
    public Task<IReadOnlyList<TrustedPublisher>> TrustedPublishersAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<TrustedPublisher>>(Publishers.Select(p => new TrustedPublisher(p.Key, p.Value, DateTime.UtcNow)).ToList());
    public Task TrustPublisherAsync(string key, string name, CancellationToken ct = default) { Publishers[key] = name; return Task.CompletedTask; }
    public Task<bool> UntrustPublisherAsync(string key, CancellationToken ct = default) => Task.FromResult(Publishers.Remove(key));
}

internal sealed class RecordingActivator(ExtensionKind kind) : IExtensionActivator
{
    public List<string> Log { get; } = [];
    public ExtensionKind Kind => kind;
    public Task ActivateAsync(InstalledExtension e, CancellationToken ct = default) { Log.Add("on:" + e.Id); return Task.CompletedTask; }
    public Task DeactivateAsync(InstalledExtension e, CancellationToken ct = default) { Log.Add("off:" + e.Id); return Task.CompletedTask; }
}

/// <summary>A source whose files and manifests the test controls, standing for a server or a paired peer.</summary>
internal sealed class FakeSource(string key, ExtensionOrigin origin) : IExtensionSource
{
    public Dictionary<string, byte[]> Files { get; set; } = [];
    public List<ExtensionManifest> Manifests { get; } = [];
    public bool Deliver { get; set; } = true;
    public string Key => key;
    public ExtensionOrigin Origin => origin;
    public string DisplayName => key;
    public Task<IReadOnlyList<ExtensionManifest>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ExtensionManifest>>(Manifests.ToList());

    public async Task<bool> DownloadAsync(ExtensionManifest manifest, string destination, CancellationToken ct = default)
    {
        if (!Deliver)
            return false;

        foreach (var (path, bytes) in Files)
        {
            var full = Path.Combine(destination, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllBytesAsync(full, bytes, ct);
        }

        return true;
    }
}

public sealed class ExtensionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lapis-ext-" + Guid.NewGuid().ToString("N"));
    private readonly MemoryExtensionStore _store = new();
    private readonly Ed25519Publisher _publisher = Ed25519Publisher.Generate();
    private readonly Blake3FileHasher _hasher = new();

    public ExtensionTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private ExtensionManager Manager(FakeSource source, params IExtensionActivator[] activators)
        => new([source], _store, _hasher, new Ed25519SignatureVerifier(), Path.Combine(_root, "installed"), activators, platform: "windows");

    private async Task<ExtensionManifest> Describe(FakeSource source, ExtensionKind kind, string id = "app.test", string version = "1.0.0", IReadOnlyList<string>? entry = null, params (string Path, string Text)[] files)
    {
        var folder = Path.Combine(_root, "pack-" + Guid.NewGuid().ToString("N"));

        foreach (var (path, text) in files)
        {
            var full = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        source.Files = files.ToDictionary(f => f.Path, f => System.Text.Encoding.UTF8.GetBytes(f.Text));
        var manifest = await ExtensionPackager.DescribeAsync(folder, id, version, kind, "Test " + id, _hasher, entry);
        source.Manifests.Add(manifest);
        return manifest;
    }

    // ----- Data-only packages -----

    [Fact]
    public async Task A_data_package_installs_on_its_hashes_alone_from_a_peer()
    {
        var peer = new FakeSource("peer", ExtensionOrigin.Peer);
        var manifest = await Describe(peer, ExtensionKind.Preset, files: [("presets.json", "{}")]);
        var activator = new RecordingActivator(ExtensionKind.Preset);

        var result = await Manager(peer, activator).InstallAsync("peer", manifest);

        result.Outcome.ShouldBe(InstallOutcome.Installed);
        File.ReadAllText(Path.Combine(result.Extension!.Folder, "files", "presets.json")).ShouldBe("{}");
        _store.Installed["app.test"].IsExecutable.ShouldBeFalse();
    }

    [Fact]
    public async Task A_file_that_differs_from_its_hash_is_refused_and_nothing_is_left_behind()
    {
        var server = new FakeSource("server", ExtensionOrigin.Server);
        var manifest = await Describe(server, ExtensionKind.Preset, files: [("presets.json", "{}")]);
        server.Files["presets.json"] = "{\"evil\":true}"u8.ToArray();
        var manager = Manager(server);

        var result = await manager.InstallAsync("server", manifest);

        result.Outcome.ShouldBe(InstallOutcome.Refused);
        result.Reason.ShouldContain("hash");
        _store.Installed.ShouldBeEmpty();
        Directory.Exists(Path.Combine(_root, "installed", "app.test")).ShouldBeFalse();
    }

    [Fact]
    public async Task A_file_the_manifest_does_not_list_is_refused()
    {
        var server = new FakeSource("server", ExtensionOrigin.Server);
        var manifest = await Describe(server, ExtensionKind.Preset, files: [("presets.json", "{}")]);
        server.Files["extra.txt"] = "x"u8.ToArray();

        (await Manager(server).InstallAsync("server", manifest)).Outcome.ShouldBe(InstallOutcome.Refused);
    }

    [Fact]
    public async Task A_missing_file_is_refused()
    {
        var server = new FakeSource("server", ExtensionOrigin.Server);
        var manifest = await Describe(server, ExtensionKind.Preset, files: [("a.json", "1"), ("b.json", "2")]);
        server.Files.Remove("b.json");

        (await Manager(server).InstallAsync("server", manifest)).Outcome.ShouldBe(InstallOutcome.Refused);
    }

    [Theory]
    [InlineData("../escape.json")]
    [InlineData("/abs.json")]
    [InlineData("a/../../b.json")]
    [InlineData("C:/x.json")]
    public async Task Paths_that_leave_the_package_are_refused(string path)
    {
        var manifest = new ExtensionManifest("app.test", "1.0.0", ExtensionKind.Preset, "x", [new ExtensionFile(path, 1, new string('a', 64))], [], []);
        var server = new FakeSource("server", ExtensionOrigin.Server);

        var result = await Manager(server).InstallAsync("server", manifest);

        result.Outcome.ShouldBe(InstallOutcome.Refused);
        ExtensionManager.IsSafeRelativePath(path).ShouldBeFalse();
    }

    [Fact]
    public async Task A_package_for_another_platform_is_neither_listed_nor_installed()
    {
        var server = new FakeSource("server", ExtensionOrigin.Server);
        var manifest = (await Describe(server, ExtensionKind.Preset, files: [("p.json", "{}")])) with { Platforms = ["linux"] };
        server.Manifests.Clear();
        server.Manifests.Add(manifest);
        var manager = Manager(server);

        (await manager.ListAvailableAsync()).ShouldBeEmpty();
        (await manager.InstallAsync("server", manifest)).Outcome.ShouldBe(InstallOutcome.Refused);
    }

    [Fact]
    public async Task A_source_that_cannot_deliver_is_a_failure_not_an_exception()
    {
        var server = new FakeSource("server", ExtensionOrigin.Server) { Deliver = false };
        var manifest = await Describe(server, ExtensionKind.Preset, files: [("p.json", "{}")]);
        server.Deliver = false;

        (await Manager(server).InstallAsync("server", manifest)).Outcome.ShouldBe(InstallOutcome.Failed);
        (await Manager(server).InstallAsync("nope", manifest)).Outcome.ShouldBe(InstallOutcome.Failed);
    }

    // ----- Executable packages -----

    private async Task<(ExtensionManifest Signed, FakeSource Source)> SignedOverlayAsync(ExtensionOrigin origin, bool trust = true, string version = "1.0.0")
    {
        var source = new FakeSource(origin == ExtensionOrigin.Peer ? "peer" : "server", origin);
        var unsigned = await Describe(source, ExtensionKind.Overlay, version: version, entry: ["steam_api64.dll"], files: [("steam_api64.dll", "MZ real")]);
        source.Manifests.Clear();
        var signed = _publisher.Sign(unsigned);
        source.Manifests.Add(signed);

        if (trust)
            await _store.TrustPublisherAsync(_publisher.PublicKey, "Lapis");

        return (signed, source);
    }

    [Fact]
    public async Task Unsigned_code_is_refused_whatever_the_source()
    {
        var source = new FakeSource("server", ExtensionOrigin.Server);
        var manifest = await Describe(source, ExtensionKind.Overlay, entry: ["a.dll"], files: [("a.dll", "MZ")]);

        var result = await Manager(source).InstallAsync("server", manifest);

        result.Outcome.ShouldBe(InstallOutcome.Refused);
        result.Reason.ShouldContain("isn't signed");
    }

    [Fact]
    public async Task Code_from_a_publisher_nobody_trusts_is_refused()
    {
        var (signed, source) = await SignedOverlayAsync(ExtensionOrigin.Server, trust: false);

        var result = await Manager(source).InstallAsync("server", signed);

        result.Outcome.ShouldBe(InstallOutcome.Refused);
        result.Reason.ShouldContain("isn't trusted");
    }

    [Fact]
    public async Task A_signature_that_does_not_verify_is_refused()
    {
        var (signed, source) = await SignedOverlayAsync(ExtensionOrigin.Server);
        var forged = signed with { DisplayName = "Something else", Signature = signed.Signature };

        var result = await Manager(source).InstallAsync("server", forged);

        result.Outcome.ShouldBe(InstallOutcome.Refused);
        result.Reason.ShouldContain("signature");
    }

    [Fact]
    public async Task Another_publishers_signature_does_not_count_for_a_trusted_key()
    {
        var (signed, source) = await SignedOverlayAsync(ExtensionOrigin.Server);
        var stranger = Ed25519Publisher.Generate().Sign(signed with { PublisherKey = null, Signature = null });
        var swapped = stranger with { PublisherKey = _publisher.PublicKey };

        (await Manager(source).InstallAsync("server", swapped)).Outcome.ShouldBe(InstallOutcome.Refused);
    }

    [Fact]
    public async Task Signed_code_from_a_trusted_publisher_waits_for_the_players_approval_then_installs()
    {
        var (signed, source) = await SignedOverlayAsync(ExtensionOrigin.Server);
        var activator = new RecordingActivator(ExtensionKind.Overlay);
        var manager = Manager(source, activator);

        var first = await manager.InstallAsync("server", signed);

        first.Outcome.ShouldBe(InstallOutcome.NeedsApproval);
        _store.Installed.ShouldBeEmpty();
        manager.Pending().Single().Manifest.Id.ShouldBe("app.test");

        var approved = await manager.ApproveAsync("app.test", "1.0.0");

        approved.Outcome.ShouldBe(InstallOutcome.Installed);
        _store.Approved.ShouldContain("app.test@1.0.0");
        _store.Installed["app.test"].IsExecutable.ShouldBeTrue();
        manager.Pending().ShouldBeEmpty();
    }

    [Fact]
    public async Task Rejecting_a_pending_package_discards_it_and_approves_nothing()
    {
        var (signed, source) = await SignedOverlayAsync(ExtensionOrigin.Peer);
        var manager = Manager(source);
        await manager.InstallAsync("peer", signed);

        await manager.RejectPendingAsync("app.test", "1.0.0");

        manager.Pending().ShouldBeEmpty();
        _store.Approved.ShouldBeEmpty();
        (await manager.ApproveAsync("app.test", "1.0.0")).Outcome.ShouldBe(InstallOutcome.Failed);
    }

    [Fact]
    public async Task Approving_one_version_does_not_approve_the_next()
    {
        var (v1, source) = await SignedOverlayAsync(ExtensionOrigin.Server);
        var manager = Manager(source);
        await manager.InstallAsync("server", v1);
        await manager.ApproveAsync("app.test", "1.0.0");

        var v2 = _publisher.Sign(v1 with { Version = "1.1.0", Signature = null });

        (await manager.InstallAsync("server", v2)).Outcome.ShouldBe(InstallOutcome.NeedsApproval);
    }

    [Fact]
    public async Task A_peers_code_installs_only_for_a_version_the_player_approved_themselves()
    {
        var (signed, source) = await SignedOverlayAsync(ExtensionOrigin.Peer);
        var manager = Manager(source);

        (await manager.InstallAsync("peer", signed)).Outcome.ShouldBe(InstallOutcome.NeedsApproval);
        _store.Installed.ShouldBeEmpty();

        // The player's approval is what counts, never the peer's say-so
        await _store.ApproveAsync(signed.Id, signed.Version, _publisher.PublicKey);
        (await manager.InstallAsync("peer", signed)).Outcome.ShouldBe(InstallOutcome.Installed);
    }

    [Fact]
    public async Task Files_swapped_while_the_package_waited_are_caught_when_it_is_approved()
    {
        var (signed, source) = await SignedOverlayAsync(ExtensionOrigin.Server);
        var manager = Manager(source);
        await manager.InstallAsync("server", signed);
        var waiting = Directory.EnumerateFiles(Path.Combine(_root, "installed", ".pending"), "steam_api64.dll", SearchOption.AllDirectories).Single();
        File.WriteAllText(waiting, "MZ tampered");

        var result = await manager.ApproveAsync("app.test", "1.0.0");

        result.Outcome.ShouldBe(InstallOutcome.Refused);
        _store.Installed.ShouldBeEmpty();
    }

    // ----- Enabling, verification, activation, removal -----

    private async Task<(ExtensionManager Manager, InstalledExtension Installed, RecordingActivator Activator)> InstalledOverlayAsync()
    {
        var (signed, source) = await SignedOverlayAsync(ExtensionOrigin.Server);
        var activator = new RecordingActivator(ExtensionKind.Overlay);
        var manager = Manager(source, activator);
        await manager.InstallAsync("server", signed);
        var result = await manager.ApproveAsync("app.test", "1.0.0");
        return (manager, result.Extension!, activator);
    }

    [Fact]
    public async Task Enabling_code_that_was_tampered_with_after_install_is_refused()
    {
        var (manager, installed, activator) = await InstalledOverlayAsync();
        File.WriteAllText(Path.Combine(installed.Folder, "files", "steam_api64.dll"), "MZ tampered");

        var verify = await manager.VerifyInstalledAsync("app.test");
        var enable = await manager.SetEnabledAsync("app.test", true);

        verify.Decision.ShouldBe(ExtensionTrustDecision.Refuse);
        enable.Outcome.ShouldBe(InstallOutcome.Refused);
        _store.Installed["app.test"].Enabled.ShouldBeFalse();
        activator.Log.ShouldBeEmpty();
    }

    [Fact]
    public async Task Enabling_intact_code_activates_it_and_disabling_deactivates_it()
    {
        var (manager, _, activator) = await InstalledOverlayAsync();

        (await manager.SetEnabledAsync("app.test", true)).Outcome.ShouldBe(InstallOutcome.Installed);
        (await manager.SetEnabledAsync("app.test", false)).Outcome.ShouldBe(InstallOutcome.Installed);

        activator.Log.ShouldBe(["on:app.test", "off:app.test"]);
    }

    [Fact]
    public async Task Code_whose_approval_was_revoked_is_disabled_at_startup_and_never_activated()
    {
        var (manager, _, activator) = await InstalledOverlayAsync();
        await manager.SetEnabledAsync("app.test", true);
        activator.Log.Clear();
        await _store.RevokeApprovalAsync("app.test", "1.0.0");

        var problems = await manager.ActivateEnabledAsync();

        problems.Single().ShouldContain("Test app.test");
        _store.Installed["app.test"].Enabled.ShouldBeFalse();
        activator.Log.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_trusted_publisher_removed_from_the_list_stops_its_code_from_enabling()
    {
        var (manager, _, _) = await InstalledOverlayAsync();
        await _store.UntrustPublisherAsync(_publisher.PublicKey);

        (await manager.SetEnabledAsync("app.test", true)).Outcome.ShouldBe(InstallOutcome.Refused);
    }

    [Fact]
    public async Task Uninstalling_deactivates_removes_the_record_and_the_files()
    {
        var (manager, installed, activator) = await InstalledOverlayAsync();
        await manager.SetEnabledAsync("app.test", true);

        (await manager.UninstallAsync("app.test")).ShouldBeTrue();

        _store.Installed.ShouldBeEmpty();
        Directory.Exists(installed.Folder).ShouldBeFalse();
        activator.Log.ShouldContain("off:app.test");
        (await manager.UninstallAsync("app.test")).ShouldBeFalse();
    }

    [Fact]
    public async Task A_data_package_activates_through_its_kinds_activator_at_startup()
    {
        var server = new FakeSource("server", ExtensionOrigin.Server);
        var manifest = await Describe(server, ExtensionKind.Discover, files: [("source.json", "{}")]);
        var activator = new RecordingActivator(ExtensionKind.Discover);
        var manager = Manager(server, activator);
        await manager.InstallAsync("server", manifest);
        await manager.SetEnabledAsync("app.test", true);
        activator.Log.Clear();

        (await manager.ActivateEnabledAsync()).ShouldBeEmpty();

        activator.Log.ShouldBe(["on:app.test"]);
    }

    // ----- Manifest checks, signatures, sources -----

    [Fact]
    public void Manifests_with_bad_ids_versions_or_duplicate_files_are_invalid()
    {
        ExtensionFile F(string p) => new(p, 1, new string('a', 64));
        ExtensionManifest M(string id = "app.test", string version = "1.0.0", params ExtensionFile[] files) => new(id, version, ExtensionKind.Preset, "x", files, [], []);

        ExtensionManager.ValidateManifest(M(files: [F("a")])).ShouldBeNull();
        ExtensionManager.ValidateManifest(M(id: "../evil", files: [F("a")])).ShouldNotBeNull();
        ExtensionManager.ValidateManifest(M(id: "", files: [F("a")])).ShouldNotBeNull();
        ExtensionManager.ValidateManifest(M(version: "", files: [F("a")])).ShouldNotBeNull();
        ExtensionManager.ValidateManifest(M(files: [F("a"), F("a")])).ShouldNotBeNull();
    }

    [Fact]
    public async Task The_signature_covers_every_field_that_matters()
    {
        var (signed, _) = await SignedOverlayAsync(ExtensionOrigin.Server);
        var verifier = new Ed25519SignatureVerifier();
        bool Valid(ExtensionManifest m) => verifier.Verify(m.PublisherKey!, m.Signature!, ExtensionManifestCanonical.Bytes(m with { Signature = null }));

        Valid(signed).ShouldBeTrue();
        Valid(signed with { Version = "9.9.9" }).ShouldBeFalse();
        Valid(signed with { EntryPoints = ["other.dll"] }).ShouldBeFalse();
        Valid(signed with { Files = [signed.Files[0] with { Blake3 = new string('0', 64) }] }).ShouldBeFalse();
        verifier.Verify("not base64!", signed.Signature!, [1, 2]).ShouldBeFalse();
        verifier.Verify(signed.PublisherKey!, "AAAA", [1, 2]).ShouldBeFalse();
    }

    [Fact]
    public async Task A_folder_source_lists_and_delivers_what_was_published_to_it()
    {
        var folder = Path.Combine(_root, "shared");
        var pack = Path.Combine(_root, "pack");
        Directory.CreateDirectory(pack);
        File.WriteAllText(Path.Combine(pack, "p.json"), "{}");
        var manifest = await ExtensionPackager.DescribeAsync(pack, "app.folder", "1.0.0", ExtensionKind.Preset, "Folder preset", _hasher);
        ExtensionFolderLayout.Publish(folder, manifest, pack);
        var source = new FolderExtensionSource("folder", "A folder", () => folder);
        var manager = new ExtensionManager([source], _store, _hasher, new Ed25519SignatureVerifier(), Path.Combine(_root, "installed"), platform: "windows");

        var listed = await manager.ListAvailableAsync();
        var result = await manager.InstallAsync("folder", listed.Single().Manifest);

        listed.Single().Origin.ShouldBe(ExtensionOrigin.Folder);
        result.Outcome.ShouldBe(InstallOutcome.Installed);
        File.ReadAllText(Path.Combine(result.Extension!.Folder, "files", "p.json")).ShouldBe("{}");
    }

    [Fact]
    public async Task A_server_without_the_route_lists_nothing()
    {
        var source = new ServerExtensionSource(() => null);

        (await source.ListAsync()).ShouldBeEmpty();
        (await source.DownloadAsync(new ExtensionManifest("a.b", "1", ExtensionKind.Preset, "x", [], [], []), _root)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_stock_server_answering_with_html_lists_nothing()
    {
        using var http = new HttpClient(new Handler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("<html></html>", System.Text.Encoding.UTF8, "text/html") })) { BaseAddress = new Uri("http://lapis.test") };
        var source = new ServerExtensionSource(() => http);

        (await source.ListAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_lapis_server_lists_its_manifests()
    {
        var manifest = new ExtensionManifest("app.srv", "1.0.0", ExtensionKind.Preset, "From server", [new("p.json", 2, new string('a', 64))], [], []);
        var json = System.Text.Json.JsonSerializer.Serialize(new[] { manifest }, ExtensionFolderLayout.Json);
        using var http = new HttpClient(new Handler(r =>
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
            response.Headers.Add("X-Lapis-Api-Version", "1");
            return response;
        })) { BaseAddress = new Uri("http://lapis.test") };

        var listed = await new ServerExtensionSource(() => http).ListAsync();

        listed.Single().Id.ShouldBe("app.srv");
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
