using Lapis.Launcher.Legacy;
using Lapis.Launcher.Services.Catalog;
using Microsoft.Extensions.Logging;
using Lapis.SDK;
using Lapis.SDK.Extensions;
using Lapis.SDK.Services;

namespace Lapis.Launcher.Services
{
    /// <summary>
    /// Cached media files: games' artwork (rows in <c>records.db</c>'s <c>GameArtwork</c>, written by the library
    /// sync) and avatars (kept with their user). Files live in the media folder as <c>{FileId}-{Crc32}</c>, or at
    /// the artwork's own local path.
    /// </summary>
    public class MediaService(
        ILogger<MediaService> logger,
        LauncherGameStore store,
        MediaClient mediaClient,
        SettingsProvider<Settings.Settings> settingsProvider) : BaseService(logger)
    {
        public Task<Media?> GetAsync(Guid id) => store.GetMediaAsync(id);

        /// <summary>The first of the game's media of <paramref name="type"/>, if any.</summary>
        public async Task<Media?> GetForGameAsync(Guid gameId, SDK.Enums.MediaType type)
            => (await store.ListMediaAsync(gameId)).FirstOrDefault(m => m.Type == type);

        public Task<List<Media>> ListForGameAsync(Guid gameId) => store.ListMediaAsync(gameId);

        /// <summary>
        /// Media that isn't a game's (an avatar) is kept with what owns it; there's nothing to store here.
        /// </summary>
        public Task<Media> AddAsync(Media entity) => Task.FromResult(entity);

        public Task<Media> UpdateAsync(Media entity) => Task.FromResult(entity);

        /// <summary>Deletes the media's cached file.</summary>
        public Task DeleteAsync(Media entity)
        {
            DeleteLocalMediaFile(entity);

            return Task.CompletedTask;
        }

        public bool FileExists(Media entity)
        {
            var path = GetImagePath(entity);

            return File.Exists(path);
        }

        public async Task<bool> FileExists(Guid id)
        {
            var path = await GetImagePath(id);

            return File.Exists(path);
        }

        public async Task<string> GetImagePath(Guid id)
        {
            var entity = await GetAsync(id);

            return GetImagePath(entity);
        }

        public string GetStoragePath()
            => AppPaths.GetConfigPath(settingsProvider.CurrentValue.Media.StoragePath);

        public string GetImagePath(Media? entity)
        {
            if (entity == null)
                return "";

            if (!string.IsNullOrWhiteSpace(entity.LocalPath))
                return entity.LocalPath;

            return Path.Combine(GetStoragePath(), $"{entity.FileId}-{entity.Crc32}");
        }

        public void DeleteLocalMediaFile(Media entity)
        {
            using (var op = Logger.BeginOperation("Deleting local media file"))
            {
                op.Enrich("Id", entity.Id);

                try
                {
                    var path = GetImagePath(entity);

                    op.Enrich("Path", path);

                    // Only files in the media folder are the launcher's to delete
                    if (File.Exists(path) && IsInStorage(path))
                        File.Delete(path);
                }
                catch (Exception ex)
                {
                    Logger?.LogError(ex, "An unknown error occurred while trying to delete a local file");
                }

                op.Complete();
            }
        }

        private bool IsInStorage(string path)
        {
            var root = Path.GetFullPath(GetStoragePath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            return Path.GetFullPath(path).StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        /// <summary>Downloads a server's media file into the media folder and records where it is.</summary>
        public async Task<FileInfo> DownloadAsync(Media entity)
        {
            var path = Path.Combine(GetStoragePath(), $"{entity.FileId}-{entity.Crc32}");

            var file = await mediaClient.DownloadAsync(new SDK.Models.Media
            {
                Id = entity.Id,
                FileId = entity.FileId,
                Crc32 = entity.Crc32,
                Name = entity.Name,
                MimeType = entity.MimeType,
                Type = entity.Type,
            }, path);

            if (file?.Exists == true && entity.GameId != null)
            {
                entity.LocalPath = file.FullName;
                await store.SetMediaPathAsync(entity.Id, file.FullName);
            }

            return file;
        }
    }
}
