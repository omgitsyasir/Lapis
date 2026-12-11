using Lapis.Launcher.Core.Acquisition.Pipeline;
using Lapis.Launcher.Core.Overlays;
using Lapis.Launcher.Services.Custom.TreeHash;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lapis.Launcher.Services.Install;

/// <summary>
/// Core's hashing ports (<see cref="ITreeHasher"/> for the pipeline's fingerprint step, <see cref="IFileHasher"/>
/// for overlay layers) over <see cref="TreeHashService"/> and BLAKE3.
/// </summary>
public sealed class Blake3TreeHasher(TreeHashService trees, ILogger<Blake3TreeHasher>? logger = null) : ITreeHasher, IFileHasher
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    public async Task<TreeHashSummary> HashAsync(string root, bool writeTreeFile, CancellationToken cancellationToken = default)
    {
        var tree = await trees.ComputeAsync(root, new TreeHashOptions { MaxParallelism = 2, GeneratedBy = "Lapis launcher" }, cancellationToken).ConfigureAwait(false);

        if (writeTreeFile)
        {
            try
            {
                await trees.WriteAsync(root, tree, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The root is recorded in records.db; the file only makes a later verification say which files changed
                _logger.LogDebug(ex, "[TreeHash] {Root} couldn't get a {File}", root, LapisTreeSpec.TreeFileName);
            }
        }

        return new TreeHashSummary(tree.Root, tree.Entries.Count, tree.Entries.Sum(e => e.Size));
    }

    public async Task<(string Blake3, long Size)> HashFileAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.ReadWrite | FileShare.Delete,
            Options = FileOptions.SequentialScan | FileOptions.Asynchronous,
            BufferSize = 0,
        });

        using var hasher = Blake3.Hasher.New();
        var buffer = new byte[1 << 20];
        long length = 0;
        int read;

        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            hasher.Update(buffer.AsSpan(0, read));
            length += read;
        }

        return (hasher.Finalize().ToString(), length);
    }
}
