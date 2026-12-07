using LANCommander.Custom.Contracts;
using LANCommander.Server.Services.Abstractions;
using LANCommander.Server.Settings.Enums;
using Octokit;
using Semver;

namespace LANCommander.Server.Custom.Updates;

/// <summary>
/// Replaces upstream's <c>GitHubService</c> so update checks, release notes and online launcher
/// downloads come from Lapis's repository (<see cref="LapisVersionInfo.RepositoryUrl"/>) instead of
/// LANCommander's.
/// </summary>
/// <remarks>
/// <para>Lapis releases are tagged with Lapis's version (<c>v0.1.0</c>) and keep upstream's asset names,
/// which carry the LANCommander base version (<c>LANCommander.Launcher-Windows-x64-v2.2.1.zip</c>), so
/// <c>UpdateService</c> parses them unchanged.</para>
/// <para><c>UpdateService</c> works in the base version's space: it asks for the release tagged
/// <c>v{base}</c> and compares <see cref="GetLatestVersionAsync"/> with the running base version. Both are
/// translated here: the running base's tag means this build's Lapis release, and a newer Lapis release
/// reads as just above the running base version.</para>
/// <para>Lapis features fail soft: a missing repository, release or workflow, or GitHub being
/// unreachable, means "no update", never an error page.</para>
/// </remarks>
public sealed class LapisGitHubService(ILogger<LapisGitHubService> logger, IVersionProvider versionProvider) : IGitHubService
{
    const string Owner = LapisVersionInfo.RepositoryOwner;
    const string Repository = LapisVersionInfo.RepositoryName;
    const string NightlyWorkflowFile = "LANCommander.Nightly.yml";

    readonly GitHubClient _client = new(new ProductHeaderValue(Repository));

    public async Task<SemVersion> GetLatestVersionAsync(ReleaseChannel releaseChannel)
    {
        var current = versionProvider.GetCurrentVersion();

        if (releaseChannel == ReleaseChannel.Nightly)
            return current;

        try
        {
            var releases = await _client.Repository.Release.GetAll(Owner, Repository, new ApiOptions { PageSize = 30, PageCount = 1 });

            var latest = releases
                .Where(r => !r.Draft && (releaseChannel == ReleaseChannel.Prerelease || !r.Prerelease))
                .Select(r => SemVersion.TryParse(r.TagName, SemVersionStyles.AllowV, out var v) ? v : null)
                .Where(v => v != null)
                .OrderByDescending(v => v, SemVersion.PrecedenceComparer)
                .FirstOrDefault();

            if (latest != null
                && SemVersion.TryParse(LapisVersionInfo.Version, SemVersionStyles.AllowV, out var running)
                && latest.ComparePrecedenceTo(running) > 0)
                return AboveBase(current);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not check {Owner}/{Repository} for Lapis updates", Owner, Repository);
        }

        return current;
    }

    public Task<Release?> GetReleaseAsync(SemVersion version) => GetReleaseAsync($"v{version.WithoutMetadata()}");

    public async Task<Release?> GetReleaseAsync(string tag)
    {
        // The running LANCommander base's tag means this build's Lapis release
        if (string.Equals(tag, $"v{versionProvider.GetCurrentVersion().WithoutMetadata()}", StringComparison.OrdinalIgnoreCase))
            tag = $"v{LapisVersionInfo.Version}";

        try
        {
            return await _client.Repository.Release.Get(Owner, Repository, tag);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException)
        {
            // Unpublished builds have no release with their tag
            logger.LogDebug(ex, "No Lapis release tagged {Tag}", tag);
            return null;
        }
    }

    public async Task<IEnumerable<Release>> GetReleasesAsync(int count)
    {
        try
        {
            return await _client.Repository.Release.GetAll(Owner, Repository, new ApiOptions { PageSize = count, PageCount = 1 });
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not list Lapis releases");
            return [];
        }
    }

    public async Task<IEnumerable<Artifact>> GetNightlyArtifactsAsync(string versionOverride = null!)
    {
        var currentVersion = versionProvider.GetCurrentVersion();

        if (!string.IsNullOrWhiteSpace(versionOverride))
            currentVersion = SemVersion.Parse(versionOverride, SemVersionStyles.AllowV);

        try
        {
            var runs = await _client.Actions.Workflows.Runs.ListByWorkflow(Owner, Repository, NightlyWorkflowFile, new WorkflowRunsRequest
            {
                HeadSha = currentVersion.Metadata,
            });

            var run = runs.WorkflowRuns.FirstOrDefault();

            return run == null ? [] : await GetWorkflowArtifactsAsync(run.Id);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not find Lapis nightly artifacts");
            return [];
        }
    }

    public async Task<IEnumerable<Artifact>> GetWorkflowArtifactsAsync(long runId)
    {
        try
        {
            var response = await _client.Actions.Artifacts.ListWorkflowArtifacts(Owner, Repository, runId);

            return response.Artifacts;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not list artifacts for Lapis workflow run #{RunId}", runId);
            return [];
        }
    }

    /// <summary>The smallest release version above <paramref name="current"/>, so it compares as newer.</summary>
    internal static SemVersion AboveBase(SemVersion current) =>
        current.IsPrerelease
            ? new SemVersion(current.Major, current.Minor, current.Patch)
            : new SemVersion(current.Major, current.Minor, current.Patch + 1);
}
