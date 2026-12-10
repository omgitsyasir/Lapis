using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Custom;
using Lapis.Launcher.Custom.Updates;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Lapis.Launcher.Tests.Custom;

public sealed class LapisUpdaterTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lapis-updates-" + Guid.NewGuid().ToString("N"));
    private readonly LapisStore _store;
    private readonly LapisUpdateSettings _settings;

    public LapisUpdaterTests()
    {
        Directory.CreateDirectory(_folder);
        _store = new LapisStore(Path.Combine(_folder, "lapis.db"));
        _settings = new LapisUpdateSettings(_store);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // --- Versions ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("lapis-v0.2.0", 0, 2, 0, "")]
    [InlineData("v1.10.3", 1, 10, 3, "")]
    [InlineData("0.2.0-dev.stage2+6219656e", 0, 2, 0, "dev.stage2")]
    [InlineData("LAPIS-V2.0", 2, 0, 0, "")]
    public void Versions_parse_from_tags_and_builds(string text, int major, int minor, int patch, string prerelease)
        => Assert.Equal(new LapisSemVer(major, minor, patch, prerelease), LapisSemVer.TryParse(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("v1")]
    [InlineData("1.2.3.4")]
    [InlineData("1.2.x")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3-a..b")]
    [InlineData("dev-latest")]
    public void Non_versions_dont_parse(string? text) => Assert.Null(LapisSemVer.TryParse(text));

    [Theory]
    [InlineData("0.2.1", "0.2.0")]
    [InlineData("0.10.0", "0.9.9")]
    [InlineData("1.0.0", "0.99.99")]
    [InlineData("0.2.0", "0.2.0-dev.stage2+abc")] // a release outranks its dev builds
    [InlineData("0.2.0-rc.2", "0.2.0-rc.1")]
    [InlineData("0.2.0-rc.10", "0.2.0-rc.2")] // numeric identifiers compare as numbers
    [InlineData("0.2.0-rc", "0.2.0-10")] // alphanumeric outranks numeric
    [InlineData("0.2.0-rc.1", "0.2.0-rc")] // more identifiers outrank fewer
    [InlineData("0.3.0-dev.stage3+a", "0.2.0")]
    public void Newer_versions_compare_higher(string newer, string older)
    {
        var a = LapisSemVer.TryParse(newer)!;
        var b = LapisSemVer.TryParse(older)!;

        Assert.True(a > b);
        Assert.True(b < a);
    }

    [Fact]
    public void Build_metadata_doesnt_count()
        => Assert.Equal(0, LapisSemVer.TryParse("0.2.0+aaaa")!.CompareTo(LapisSemVer.TryParse("v0.2.0+bbbb")));

    // --- Release JSON -------------------------------------------------------------------------------

    private const string ReleaseJson = """
        {
          "tag_name": "lapis-v0.3.0",
          "name": "Lapis v0.3.0",
          "body": "Notes",
          "html_url": "https://github.com/omgitsyasir/Lapis/releases/tag/lapis-v0.3.0",
          "draft": false,
          "prerelease": false,
          "published_at": "2026-12-01T10:00:00Z",
          "assets": [
            { "name": "Lapis-win-x64-v0.3.0.zip", "browser_download_url": "https://example.invalid/zip", "size": 10 },
            { "name": "Lapis-Setup-0.3.0-win-x64.exe.sha256", "browser_download_url": "https://example.invalid/sha", "size": 90 },
            { "name": "Lapis-Setup-0.3.0-win-x64.exe", "browser_download_url": "https://example.invalid/setup", "size": 1234 },
            { "name": 5, "browser_download_url": "https://example.invalid/bad" },
            "not an asset"
          ],
          "unknown": { "ignored": true }
        }
        """;

    [Fact]
    public void Release_json_is_read_field_by_field()
    {
        var release = GitHubReleaseParser.Parse(ReleaseJson)!;

        Assert.Equal("lapis-v0.3.0", release.TagName);
        Assert.Equal("Lapis v0.3.0", release.Name);
        Assert.Equal(new LapisSemVer(0, 3, 0, ""), release.Version);
        Assert.False(release.Draft);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), release.PublishedAt);
        Assert.Equal(3, release.Assets.Count);
        Assert.Equal(1234, release.Assets.Single(a => a.Name.EndsWith(".exe")).Size);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"message\":\"Not Found\"}")]
    [InlineData("{\"tag_name\":42}")]
    public void Bad_release_json_is_no_release(string? json) => Assert.Null(GitHubReleaseParser.Parse(json));

    // --- Assets and checksums -------------------------------------------------------------------------

    [Fact]
    public void The_windows_installer_and_its_checksum_are_selected()
    {
        var release = GitHubReleaseParser.Parse(ReleaseJson)!;

        var installer = UpdateAssetSelector.SelectInstaller(release)!;
        Assert.Equal("Lapis-Setup-0.3.0-win-x64.exe", installer.Name);
        Assert.Equal("Lapis-Setup-0.3.0-win-x64.exe.sha256", UpdateAssetSelector.SelectChecksum(release, installer)!.Name);
    }

    [Theory]
    [InlineData("Lapis-Setup-0.3.0-win-x64.exe.sha256")]
    [InlineData("Lapis-Setup-0.3.0-linux-x64.exe")]
    [InlineData("Lapis-win-x64-v0.3.0.zip")]
    [InlineData("Lapis-Setup--win-x64.exe")]
    [InlineData("Other-Setup-0.3.0-win-x64.exe")]
    public void Other_assets_arent_the_installer(string name)
    {
        var release = new GitHubRelease("lapis-v0.3.0", null, null, null, false, false, null,
            [new GitHubReleaseAsset(name, "https://example.invalid/a", 1)]);

        Assert.Null(UpdateAssetSelector.SelectInstaller(release));
    }

    [Fact]
    public void Checksum_files_are_read_bare_or_in_sha256sum_format()
    {
        var hash = new string('a', 32) + new string('B', 32);

        Assert.Equal(hash.ToLowerInvariant(), UpdateAssetSelector.ParseChecksum(hash + "\n"));
        Assert.Equal(hash.ToLowerInvariant(), UpdateAssetSelector.ParseChecksum($"{hash}  Lapis-Setup-0.3.0-win-x64.exe"));

        var other = new string('c', 64);
        Assert.Equal(hash.ToLowerInvariant(), UpdateAssetSelector.ParseChecksum(
            $"{other}  Lapis-win-x64-v0.3.0.zip\r\n{hash} *Lapis-Setup-0.3.0-win-x64.exe\r\n", "Lapis-Setup-0.3.0-win-x64.exe"));

        Assert.Null(UpdateAssetSelector.ParseChecksum("not a hash"));
        Assert.Null(UpdateAssetSelector.ParseChecksum(new string('a', 63)));
    }

    [Fact]
    public async Task Sha256_verification_matches_only_the_right_hash()
    {
        var file = Path.Combine(_folder, "setup.exe");
        await File.WriteAllTextAsync(file, "installer bytes");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("installer bytes")));

        Assert.True(await GitHubReleaseUpdateService.VerifySha256Async(file, hash.ToLowerInvariant()));
        Assert.True(await GitHubReleaseUpdateService.VerifySha256Async(file, " " + hash + " "));
        Assert.False(await GitHubReleaseUpdateService.VerifySha256Async(file, new string('0', 64)));
    }

    // --- Settings ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("someone/fork", "someone/fork")]
    [InlineData("https://github.com/someone/fork.git", "someone/fork")]
    [InlineData("github.com/someone/fork/", "someone/fork")]
    [InlineData("someone", null)]
    [InlineData("someone/fork/extra", null)]
    [InlineData("../../etc", null)]
    [InlineData("some one/fork", null)]
    public void Repositories_are_owner_and_name(string input, string? expected)
        => Assert.Equal(expected, LapisUpdateSettings.Normalize(input));

    [Fact]
    public void Repository_defaults_to_lapis_and_saves()
    {
        Assert.Equal("omgitsyasir/Lapis", _settings.Repository);
        Assert.True(_settings.CheckOnStartup);

        Assert.False(_settings.SetRepository("not a repo"));
        Assert.Equal("omgitsyasir/Lapis", _settings.Repository);

        Assert.True(_settings.SetRepository("https://github.com/someone/fork"));
        _settings.SetCheckOnStartup(false);

        var reloaded = new LapisUpdateSettings(_store);
        Assert.Equal("someone/fork", reloaded.Repository);
        Assert.False(reloaded.CheckOnStartup);

        Assert.True(reloaded.SetRepository(""));
        Assert.Equal("omgitsyasir/Lapis", reloaded.Repository);
    }

    // --- Checking ---------------------------------------------------------------------------------------

    private GitHubReleaseUpdateService Service(StubHandler handler, string current = "0.2.0")
        => new(() => new HttpClient(handler, disposeHandler: false), _settings, currentVersion: current,
            downloadDirectory: Path.Combine(_folder, "LapisUpdate"), installDirectory: _folder);

    [Fact]
    public async Task A_newer_release_is_available_with_its_installer()
    {
        var handler = new StubHandler(_ => Json(ReleaseJson));
        var service = Service(handler);
        var changed = 0;
        service.Changed += (_, _) => changed++;

        var result = await service.CheckAsync();

        Assert.Equal(UpdateCheckStatus.Available, result.Status);
        Assert.True(result.CanInstall);
        Assert.Equal("Lapis-Setup-0.3.0-win-x64.exe", result.Installer!.Name);
        Assert.Same(result, service.Latest);
        Assert.Equal(1, changed);
        Assert.Equal("https://api.github.com/repos/omgitsyasir/Lapis/releases/latest", handler.Requests.Single().ToString());
    }

    [Fact]
    public async Task The_configured_repository_is_asked()
    {
        _settings.SetRepository("someone/fork");
        var handler = new StubHandler(_ => Json(ReleaseJson));

        await Service(handler).CheckAsync();

        Assert.Equal("https://api.github.com/repos/someone/fork/releases/latest", handler.Requests.Single().ToString());
    }

    [Theory]
    [InlineData("0.3.0")]
    [InlineData("0.4.0-dev.stage4+abcdef12")]
    public async Task The_same_or_a_newer_build_is_up_to_date(string current)
    {
        var result = await Service(new StubHandler(_ => Json(ReleaseJson)), current).CheckAsync();

        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
        Assert.False(result.CanInstall);
    }

    [Fact]
    public async Task A_dev_build_is_offered_its_release()
    {
        var result = await Service(new StubHandler(_ => Json(ReleaseJson)), "0.3.0-dev.stage2+6219656e").CheckAsync();

        Assert.Equal(UpdateCheckStatus.Available, result.Status);
    }

    [Fact]
    public async Task A_release_without_an_installer_is_available_but_not_installable()
    {
        var json = """{ "tag_name": "lapis-v0.3.0", "assets": [ { "name": "Lapis-win-x64-v0.3.0.zip", "browser_download_url": "https://example.invalid/zip" } ] }""";

        var result = await Service(new StubHandler(_ => Json(json))).CheckAsync();

        Assert.Equal(UpdateCheckStatus.Available, result.Status);
        Assert.False(result.CanInstall);
    }

    [Fact]
    public async Task No_published_release_is_not_an_error()
    {
        var result = await Service(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))).CheckAsync();

        Assert.Equal(UpdateCheckStatus.NoRelease, result.Status);
    }

    [Fact]
    public async Task A_non_version_tag_is_no_release()
    {
        var result = await Service(new StubHandler(_ => Json("""{ "tag_name": "dev-latest" }"""))).CheckAsync();

        Assert.Equal(UpdateCheckStatus.NoRelease, result.Status);
    }

    [Fact]
    public async Task Offline_checks_fail_quietly()
    {
        var service = Service(new StubHandler(_ => throw new HttpRequestException("No such host is known.")));

        var result = await service.CheckAsync();

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.False(result.CanInstall);
        Assert.Equal(UpdateCheckStatus.Failed, service.Latest.Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)] // rate limited
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Github_errors_fail_quietly(HttpStatusCode status)
    {
        var result = await Service(new StubHandler(_ => new HttpResponseMessage(status))).CheckAsync();

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
    }

    [Fact]
    public async Task Cancelling_a_check_is_honoured()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(new StubHandler(_ => Json(ReleaseJson))).CheckAsync(cancel.Token));
    }

    [Fact]
    public void A_folder_without_the_uninstaller_is_a_portable_copy()
    {
        var service = Service(new StubHandler(_ => Json(ReleaseJson)));
        Assert.False(service.IsInstalledCopy);

        File.WriteAllText(Path.Combine(_folder, "unins000.exe"), "");
        Assert.Equal(OperatingSystem.IsWindows(), service.IsInstalledCopy);
    }

    // --- Downloading ------------------------------------------------------------------------------------

    private static readonly byte[] InstallerBytes = Encoding.UTF8.GetBytes("MZ pretend installer");

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private StubHandler DownloadHandler(string? checksum) => new(request => request.RequestUri!.AbsoluteUri switch
    {
        "https://example.invalid/setup" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(InstallerBytes) },
        "https://example.invalid/sha" when checksum != null => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(checksum) },
        "https://example.invalid/sha" => new HttpResponseMessage(HttpStatusCode.NotFound),
        _ => Json(ReleaseJson),
    });

    [Fact]
    public async Task The_installer_downloads_and_matches_its_checksum()
    {
        var service = Service(DownloadHandler($"{Hash(InstallerBytes)}  Lapis-Setup-0.3.0-win-x64.exe"));
        var result = await service.CheckAsync();
        var reports = new List<(long, long)>();

        var path = await service.DownloadAsync(result, new SyncProgress(reports.Add));

        Assert.Equal(Path.Combine(_folder, "LapisUpdate", "Lapis-Setup-0.3.0-win-x64.exe"), path);
        Assert.Equal(InstallerBytes, await File.ReadAllBytesAsync(path));
        Assert.Equal((long)InstallerBytes.Length, reports.Last().Item1);
        Assert.False(File.Exists(path + ".part"));
    }

    [Fact]
    public async Task A_mismatched_checksum_deletes_the_download()
    {
        var service = Service(DownloadHandler(new string('0', 64)));
        var result = await service.CheckAsync();

        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(result));

        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_folder, "LapisUpdate")));
    }

    [Fact]
    public async Task A_release_without_a_checksum_still_downloads()
    {
        var json = ReleaseJson.Replace("Lapis-Setup-0.3.0-win-x64.exe.sha256", "unrelated.txt");
        var service = Service(new StubHandler(request => request.RequestUri!.AbsoluteUri == "https://example.invalid/setup"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(InstallerBytes) }
            : Json(json)));

        var path = await service.DownloadAsync(await service.CheckAsync());

        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task An_unsafe_installer_name_or_url_is_refused()
    {
        var release = new GitHubRelease("lapis-v0.3.0", null, null, null, false, false, null, []);
        var service = Service(new StubHandler(_ => throw new InvalidOperationException("no request expected")));

        var badName = new UpdateCheckResult(UpdateCheckStatus.Available, "", Release: release,
            Installer: new GitHubReleaseAsset(@"..\Lapis-Setup-1-win-x64.exe", "https://example.invalid/setup", 1));
        var http = new UpdateCheckResult(UpdateCheckStatus.Available, "", Release: release,
            Installer: new GitHubReleaseAsset("Lapis-Setup-1-win-x64.exe", "http://example.invalid/setup", 1));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadAsync(badName));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadAsync(http));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadAsync(UpdateCheckResult.NotChecked));
    }

    [Fact]
    public void The_installer_runs_silently_and_relaunches()
        => Assert.Equal(["/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CLOSEAPPLICATIONS", "/FORCECLOSEAPPLICATIONS", "/RESTARTAPPLICATIONS", "/relaunch=1"],
            GitHubReleaseUpdateService.InstallerArguments);

    // --- Release notes ----------------------------------------------------------------------------------

    [Fact]
    public void Release_notes_summary_keeps_the_changes_in_plain_text()
    {
        const string notes = """
            Lapis **v0.3.0**, based on LANCommander v2.2.1.

            ## Downloads

            | Asset | What it is |
            |---|---|
            | `Lapis-win-x64-v0.3.0.zip` | Launcher |

            ```
            docker pull ghcr.io/omgitsyasir/lapis-server:v0.3.0
            ```

            ## Changes

            ### Launcher

            - Add the Windows installer ([`abcdef12`](https://github.com/omgitsyasir/Lapis/commit/abcdef1234))
            - Fix **bold** things

            **Full changelog:** https://github.com/omgitsyasir/Lapis/compare/a...b
            """;

        var summary = ReleaseNotesSummary.Summarize(notes);

        Assert.Equal("Launcher\n\n• Add the Windows installer\n• Fix bold things", summary.Replace("\r", ""));
    }

    [Fact]
    public void Long_release_notes_are_cut_at_a_line()
    {
        var notes = string.Join("\n", Enumerable.Range(1, 100).Select(i => $"- Change number {i}"));

        var summary = ReleaseNotesSummary.Summarize(notes, 200);

        Assert.True(summary.Length <= 203);
        Assert.EndsWith("…", summary);
        Assert.StartsWith("• Change number 1\n", summary);
    }

    // --- Helpers ----------------------------------------------------------------------------------------

    private static HttpResponseMessage Json(string json)
        => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class SyncProgress(Action<(long, long)> report) : IProgress<(long Received, long Total)>
    {
        public void Report((long Received, long Total) value) => report(value);
    }
}
