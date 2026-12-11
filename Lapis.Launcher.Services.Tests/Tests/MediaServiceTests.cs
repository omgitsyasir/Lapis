using Lapis.Launcher.Services.Tests.Helpers;
using Lapis.SDK.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;
using SdkMedia = Lapis.SDK.Models.Manifest.Media;

namespace Lapis.Launcher.Services.Tests.Tests;

/// <summary>A server game's media, recorded in records.db with the file cached in the media folder.</summary>
public class MediaServiceTests : IAsyncLifetime
{
    private readonly TestRecords _records = new();

    public Task InitializeAsync() => _records.Records.MigrateAsync();

    public async Task DisposeAsync() => await _records.DisposeAsync();

    private MediaService CreateSubject()
    {
        var settings = new Settings.Settings();
        settings.Media.StoragePath = _records.MediaFolder;

        // Only records.db and the file system are exercised, so the SDK client is never touched
        return new MediaService(NullLogger<MediaService>.Instance, _records.Store, mediaClient: null!, TestSettingsProvider.Create(settings));
    }

    private static SdkMedia Media(MediaType type) => new()
    {
        Id = Guid.NewGuid(),
        FileId = Guid.NewGuid(),
        Type = type,
        Crc32 = "abcd1234",
        MimeType = "image/jpeg",
    };

    private string Cache(SdkMedia media)
    {
        var path = Path.Combine(_records.MediaFolder, $"{media.FileId}-{media.Crc32}");
        File.WriteAllText(path, "cached");
        return path;
    }

    [Fact]
    public async Task Imported_media_is_listed_and_files_already_cached_are_found()
    {
        var cover = Media(MediaType.Cover);
        var hero = Media(MediaType.Background);
        var coverPath = Cache(cover);
        var id = Guid.NewGuid();

        var pending = await _records.Store.ImportServerGameAsync(
            new SDK.Models.Manifest.Game { Id = id, Title = "Quake", Media = [cover, hero] }, true, _records.MediaFolder);

        // Only what isn't cached yet is left to download
        pending.Select(m => m.Id).ShouldBe([hero.Id]);

        var subject = CreateSubject();
        (await subject.ListForGameAsync(id)).Select(m => m.Id).ShouldBe([cover.Id, hero.Id], ignoreOrder: true);

        var found = (await subject.GetForGameAsync(id, MediaType.Cover))!;
        found.Id.ShouldBe(cover.Id);
        found.GameId.ShouldBe(id);
        subject.GetImagePath(found).ShouldBe(coverPath);
        subject.FileExists(found).ShouldBeTrue();
        (await subject.GetAsync(hero.Id))!.Type.ShouldBe(MediaType.Background);

        // A download records where the file went
        var heroPath = Cache(hero);
        await _records.Store.SetMediaPathAsync(hero.Id, heroPath);
        (await subject.FileExists(hero.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task Media_the_server_no_longer_has_goes_from_the_list()
    {
        var kept = Media(MediaType.Cover);
        var removed = Media(MediaType.Background);
        var id = Guid.NewGuid();

        await _records.Store.ImportServerGameAsync(new SDK.Models.Manifest.Game { Id = id, Title = "Quake", Media = [kept, removed] }, true, _records.MediaFolder);
        await _records.Store.ImportServerGameAsync(new SDK.Models.Manifest.Game { Id = id, Title = "Quake", Media = [kept] }, true, _records.MediaFolder);

        (await CreateSubject().ListForGameAsync(id)).Select(m => m.Id).ShouldBe([kept.Id]);
    }

    [Fact]
    public async Task Another_games_media_is_its_own()
    {
        var quake = Guid.NewGuid();
        var doom = Guid.NewGuid();
        await _records.Store.ImportServerGameAsync(new SDK.Models.Manifest.Game { Id = quake, Title = "Quake", Media = [Media(MediaType.Cover)] }, true, _records.MediaFolder);
        await _records.Store.ImportServerGameAsync(new SDK.Models.Manifest.Game { Id = doom, Title = "Doom", Media = [Media(MediaType.Cover)] }, true, _records.MediaFolder);

        // Re-importing one game without media leaves the other's alone
        await _records.Store.ImportServerGameAsync(new SDK.Models.Manifest.Game { Id = quake, Title = "Quake" }, true, _records.MediaFolder);

        (await CreateSubject().ListForGameAsync(quake)).ShouldBeEmpty();
        (await CreateSubject().ListForGameAsync(doom)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Deleting_only_removes_files_in_the_media_folder()
    {
        var inside = Media(MediaType.Cover);
        var insidePath = Cache(inside);

        var outsidePath = Path.Combine(_records.Folder, "player-art.jpg");
        File.WriteAllText(outsidePath, "mine");

        var subject = CreateSubject();
        await subject.DeleteAsync(new Legacy.Media { Id = inside.Id, FileId = inside.FileId, Crc32 = inside.Crc32 });
        await subject.DeleteAsync(new Legacy.Media { Id = Guid.NewGuid(), LocalPath = outsidePath });

        File.Exists(insidePath).ShouldBeFalse();
        File.Exists(outsidePath).ShouldBeTrue();
    }
}
