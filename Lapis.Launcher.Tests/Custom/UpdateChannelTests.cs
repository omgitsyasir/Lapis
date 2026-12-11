using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Custom;
using Lapis.Launcher.Custom.Updates;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>The Stable / Dev update channel: its setting, and the rolling dev-latest release told apart by commit.</summary>
public sealed class UpdateChannelTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lapis-channel-" + Guid.NewGuid().ToString("N"));
    private readonly LapisStore _store;
    private readonly LapisUpdateSettings _settings;

    public UpdateChannelTests()
    {
        Directory.CreateDirectory(_folder);
        _store = new LapisStore(Path.Combine(_folder, "lapis.db"));
        _settings = new LapisUpdateSettings(_store);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }

    private const string DevJson = """
        { "tag_name": "dev-latest", "name": "Lapis dev", "prerelease": true, "draft": false,
          "target_commitish": "abcdef0123456789abcdef0123456789abcdef01",
          "assets": [
            { "name": "Lapis-Setup-0.2.0-dev.stage2.abcdef01-win-x64.exe", "browser_download_url": "https://example.invalid/setup", "size": 10 },
            { "name": "Lapis-Setup-0.2.0-dev.stage2.abcdef01-win-x64.exe.sha256", "browser_download_url": "https://example.invalid/sum", "size": 90 } ] }
        """;

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private (GitHubReleaseUpdateService Service, Stub Handler) Service(string current, string json = DevJson)
    {
        var handler = new Stub(_ => Json(json));
        return (new GitHubReleaseUpdateService(() => new HttpClient(handler, disposeHandler: false), _settings, currentVersion: current,
            downloadDirectory: Path.Combine(_folder, "dl"), installDirectory: _folder), handler);
    }

    // --- The setting ---

    [Fact]
    public void The_channel_is_stable_until_the_player_opts_in_and_is_remembered()
    {
        Assert.Equal(UpdateChannel.Stable, _settings.Channel);

        _settings.SetChannel(UpdateChannel.Dev);
        Assert.Equal(UpdateChannel.Dev, new LapisUpdateSettings(_store).Channel);

        // Other settings keep it
        _settings.SetCheckOnStartup(false);
        Assert.Equal(UpdateChannel.Dev, new LapisUpdateSettings(_store).Channel);

        _settings.SetChannel(UpdateChannel.Stable);
        Assert.Equal(UpdateChannel.Stable, new LapisUpdateSettings(_store).Channel);
    }

    [Fact]
    public void An_unreadable_or_unknown_channel_reads_as_stable()
    {
        _store.Set(LapisUpdateSettings.StoreKey, """{ "Channel": 42 }""");
        Assert.Equal(UpdateChannel.Stable, _settings.Channel);

        _store.Set(LapisUpdateSettings.StoreKey, "{ nonsense");
        Assert.Equal(UpdateChannel.Stable, _settings.Channel);

        // Settings saved before channels existed
        _store.Set(LapisUpdateSettings.StoreKey, """{ "Repository": null, "CheckOnStartup": true }""");
        Assert.Equal(UpdateChannel.Stable, _settings.Channel);
    }

    // --- Commits ---

    [Theory]
    [InlineData("0.2.0-dev.stage2+6219656E", "6219656e")]
    [InlineData("0.2.0-dev.stage2+local", null)]
    [InlineData("0.2.0", null)]
    [InlineData("", null)]
    public void A_builds_commit_is_in_its_version(string version, string? commit)
        => Assert.Equal(commit, DevBuilds.CommitOfVersion(version));

    [Fact]
    public void A_dev_releases_commit_comes_from_its_installer_then_its_target_then_its_notes()
    {
        Assert.Equal("abcdef01", DevBuilds.CommitOfRelease(GitHubReleaseParser.Parse(DevJson)!));

        var noInstaller = GitHubReleaseParser.Parse("""{ "tag_name": "dev-latest", "target_commitish": "ABCDEF0123456789ABCDEF0123456789ABCDEF01" }""")!;
        Assert.Equal("abcdef0123456789abcdef0123456789abcdef01", DevBuilds.CommitOfRelease(noInstaller));

        var notes = GitHubReleaseParser.Parse("""{ "tag_name": "dev-latest", "target_commitish": "dev", "body": "| Commit | [`1234abcd`](https://x) |" }""")!;
        Assert.Equal("1234abcd", DevBuilds.CommitOfRelease(notes));

        Assert.Null(DevBuilds.CommitOfRelease(GitHubReleaseParser.Parse("""{ "tag_name": "dev-latest", "target_commitish": "main" }""")!));
    }

    [Theory]
    [InlineData("abcdef01", "abcdef01", false)]
    [InlineData("abcdef01", "abcdef0123456789abcdef0123456789abcdef01", false)]
    [InlineData("abcdef01", "12345678", true)]
    [InlineData(null, "12345678", true)]
    [InlineData("abcdef01", null, false)]
    public void A_release_is_different_when_its_commit_is_not_the_running_one(string? running, string? release, bool different)
        => Assert.Equal(different, DevBuilds.IsDifferent(running, release));

    // --- Checking ---

    [Fact]
    public async Task Stable_never_asks_for_dev_latest()
    {
        var (service, handler) = Service("0.2.0-dev.stage2+11111111", """{ "tag_name": "lapis-v0.2.0", "assets": [] }""");

        var result = await service.CheckAsync();

        Assert.EndsWith("/releases/latest", handler.Requests.Single().AbsolutePath);
        Assert.Equal(UpdateCheckStatus.Available, result.Status);
    }

    [Fact]
    public async Task Dev_asks_for_the_dev_latest_tag_and_offers_a_new_commit_with_its_installer()
    {
        _settings.SetChannel(UpdateChannel.Dev);
        var (service, handler) = Service("0.2.0-dev.stage2+11111111");

        var result = await service.CheckAsync();

        Assert.EndsWith("/releases/tags/dev-latest", handler.Requests.Single().AbsolutePath);
        Assert.Equal(UpdateCheckStatus.Available, result.Status);
        Assert.True(result.CanInstall);
        Assert.Equal("dev abcdef01", result.AvailableLabel);
        Assert.Equal("Lapis-Setup-0.2.0-dev.stage2.abcdef01-win-x64.exe", result.Installer!.Name);
    }

    [Fact]
    public async Task Dev_is_up_to_date_on_the_same_commit_even_though_the_tag_never_changes()
    {
        _settings.SetChannel(UpdateChannel.Dev);
        var (service, _) = Service("0.2.0-dev.stage2+ABCDEF01");

        var first = await service.CheckAsync();
        Assert.Equal(UpdateCheckStatus.UpToDate, first.Status);
        Assert.False(first.CanInstall);
    }

    [Fact]
    public async Task A_stable_build_on_the_dev_channel_is_offered_the_dev_build()
    {
        _settings.SetChannel(UpdateChannel.Dev);
        var (service, _) = Service("0.3.0");

        Assert.Equal(UpdateCheckStatus.Available, (await service.CheckAsync()).Status);
    }

    [Fact]
    public async Task Dev_without_a_dev_latest_release_is_no_release_not_an_error()
    {
        _settings.SetChannel(UpdateChannel.Dev);
        var handler = new Stub(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var service = new GitHubReleaseUpdateService(() => new HttpClient(handler, disposeHandler: false), _settings, currentVersion: "0.2.0",
            downloadDirectory: Path.Combine(_folder, "dl"), installDirectory: _folder);

        Assert.Equal(UpdateCheckStatus.NoRelease, (await service.CheckAsync()).Status);
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public System.Collections.Generic.List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }
}
