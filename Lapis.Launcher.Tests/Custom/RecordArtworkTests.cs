using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Custom.Discover;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Records;
using Lapis.Launcher.Records.Models;
using Lapis.SDK.Enums;
using Xunit;

namespace Lapis.Launcher.Tests.Custom;

/// <summary>Artwork saved for games no server holds, found by canonical id or alias, and handed to the game page as media.</summary>
public sealed class RecordArtworkTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lapis-artwork-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // Never created, or still held
        }
    }

    private RecordArtwork Create(Func<HttpRequestMessage, HttpResponseMessage>? respond = null)
        => new(new FakeHttp(respond ?? (_ => new HttpResponseMessage(HttpStatusCode.NotFound))), () => _folder);

    private static HttpResponseMessage Image(string mediaType = "image/jpeg")
    {
        var content = new ByteArrayContent([1, 2, 3]);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    [Fact]
    public void File_ids_are_stable_per_game_and_kind_and_named_like_upstream_media()
    {
        Assert.Equal(RecordArtwork.FileId("steam:620", MediaType.Cover), RecordArtwork.FileId("STEAM:620", MediaType.Cover));
        Assert.NotEqual(RecordArtwork.FileId("steam:620", MediaType.Cover), RecordArtwork.FileId("steam:620", MediaType.Logo));
        Assert.NotEqual(RecordArtwork.FileId("steam:620", MediaType.Cover), RecordArtwork.FileId("steam:400", MediaType.Cover));

        var artwork = Create();
        Assert.Equal($"{RecordArtwork.FileId("steam:620", MediaType.Cover)}-{RecordArtwork.Crc}", Path.GetFileName(artwork.PathFor("steam:620", MediaType.Cover)));
    }

    [Fact]
    public void Art_saved_under_an_old_id_is_still_the_records()
    {
        var artwork = Create();
        var record = new GameRecord { Id = Guid.NewGuid(), CanonicalId = "steam:620" };
        record.Aliases.Add(new GameIdentityAlias { CanonicalId = "local:portal-2" });

        Assert.Null(artwork.Find(record, MediaType.Cover));
        Assert.Empty(artwork.MediaFor(record));

        Directory.CreateDirectory(_folder);
        File.WriteAllBytes(artwork.PathFor("local:portal-2", MediaType.Cover), [1]);
        File.WriteAllBytes(artwork.PathFor("steam:620", MediaType.Logo), [1]);

        Assert.Equal(artwork.PathFor("local:portal-2", MediaType.Cover), artwork.Find(record, MediaType.Cover));

        var media = artwork.MediaFor(record);
        Assert.Equal([MediaType.Cover, MediaType.Logo], media.Select(m => m.Type));
        Assert.All(media, m => Assert.Equal(RecordArtwork.Crc, m.Crc32));
        Assert.Equal(RecordArtwork.FileId("local:portal-2", MediaType.Cover), media[0].FileId);
        Assert.Equal("image/png", media[1].MimeType);
    }

    [Fact]
    public async Task Steam_art_is_saved_once_falling_back_to_the_header_for_a_missing_cover()
    {
        var asked = new List<string>();
        var artwork = Create(request =>
        {
            var url = request.RequestUri!.ToString();
            asked.Add(url);

            return url.EndsWith("library_600x900.jpg", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : url.EndsWith("logo.png", StringComparison.Ordinal) ? Image("text/html") // a proxy's page is not a logo
                : Image();
        });

        var changed = 0;
        artwork.Changed += () => changed++;

        Assert.True(await artwork.CacheSteamAsync(620));
        Assert.Equal(1, changed);

        Assert.True(File.Exists(artwork.PathFor("steam:620", MediaType.Cover)));
        Assert.True(File.Exists(artwork.PathFor("steam:620", MediaType.Background)));
        Assert.False(File.Exists(artwork.PathFor("steam:620", MediaType.Logo)));
        Assert.Contains(asked, u => u.EndsWith("header.jpg", StringComparison.Ordinal));
        Assert.Empty(Directory.EnumerateFiles(_folder, "*.tmp"));

        // Saved kinds aren't fetched again; the missing logo is
        asked.Clear();
        Assert.False(await artwork.CacheSteamAsync(620));
        Assert.Equal(["logo.png"], asked.Select(u => u[(u.LastIndexOf('/') + 1)..]));
    }

    [Fact]
    public async Task Backfill_asks_once_per_record_only_steam_game_without_a_cover()
    {
        var asked = new List<string>();
        var artwork = Create(request =>
        {
            asked.Add(request.RequestUri!.ToString());
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var local = new GameRecord { Id = Guid.NewGuid(), CanonicalId = "steam:620" };
        var served = new GameRecord { Id = Guid.NewGuid(), CanonicalId = "steam:400" };
        served.SourceBindings.Add(new SourceBinding { Provider = SourceProviders.LapisServer, Scope = "s", ExternalKey = Guid.NewGuid().ToString() });
        var notSteam = new GameRecord { Id = Guid.NewGuid(), CanonicalId = "local:thing" };

        await artwork.BackfillAsync([local, served, notSteam]);
        Assert.NotEmpty(asked);
        Assert.All(asked, u => Assert.Contains("/620/", u));

        asked.Clear();
        await artwork.BackfillAsync([local]);
        Assert.Empty(asked);
    }

    private sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> respond) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(respond));

        private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(respond(request));
        }
    }
}
