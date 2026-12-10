using Lapis.SDK;
using Lapis.SDK.Extensions;
using Lapis.Server.Services;
using Lapis.Server.Services.Models;
using Microsoft.Extensions.Options;

namespace Lapis.Server.Jobs.Background
{
    public class DownloadLauncherArtifacts(
        ILogger<DownloadLauncherArtifacts> logger,
        IOptions<Settings.Settings> settings,
        HttpClient httpClient,
        UpdateService updateService) : BaseBackgroundJob(logger)
    {
        public override async Task ExecuteAsync()
        {
            var artifacts = await updateService.GetLauncherArtifactsFromGitHubAsync().ToListAsync();
            var localArtifacts = updateService.GetLauncherArtifactsFromLocalFiles();

            var allowedArtifacts = artifacts.Where(a =>
                settings.Value.Server.Launcher.Architectures.Contains(a.Architecture) &&
                settings.Value.Server.Launcher.Platforms.Contains(a.Platform))
                .ToList();

            foreach (var artifact in allowedArtifacts)
            {
                using (var op = logger?.BeginOperation("Downloading launcher artifact {ArtifactName} from GitHub", artifact.Name))
                {
                    if (!localArtifacts.Any(a => a.Name.EndsWith(artifact.Name)))
                    {
                        using (var downloadStream = await httpClient.GetStreamAsync(artifact.Url))
                        using (var fs = new FileStream(AppPaths.ResolveStorageLocationPath(settings.Value.Server.Launcher.StoragePath, artifact.Name), FileMode.Create))
                        {
                            await downloadStream.CopyToAsync(fs);
                            op.Complete();
                        }
                    }
                }
            }
        }
    }
}
