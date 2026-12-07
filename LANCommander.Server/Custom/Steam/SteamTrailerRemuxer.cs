using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using LANCommander.Server.Services;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace LANCommander.Server.Custom.Steam;

/// <summary>
/// Turns a Steam store trailer, which Steam now serves only as adaptive HLS (<c>hls_264_master.m3u8</c>), into
/// one MP4 with the server's ffmpeg (Settings, Media tools), copying the streams without re-encoding.
/// <list type="bullet">
/// <item>The Steam store import writes it to a file and stores it as media.</item>
/// <item>
/// The media search can only hand the server a URL to download, so its trailer results point at
/// <c>/api/Custom/Steam/TrailerRemux</c> on the server's own loopback address, signed with a key that lives as
/// long as the process: the endpoint remuxes only URLs this server minted, and only from Steam's hosts.
/// </item>
/// </list>
/// </summary>
public sealed class SteamTrailerRemuxer(IServer server, ILogger<SteamTrailerRemuxer> logger)
{
    public const string RemuxRoute = "/Steam/TrailerRemux";

    static readonly byte[] SigningKey = RandomNumberGenerator.GetBytes(32);

    public static bool IsHls(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);

    public static string Sign(string source) =>
        Convert.ToHexString(HMACSHA256.HashData(SigningKey, Encoding.UTF8.GetBytes(source)));

    public static bool Verify(string? source, string? signature) =>
        !string.IsNullOrEmpty(source) && !string.IsNullOrEmpty(signature)
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign(source)), Encoding.ASCII.GetBytes(signature.ToUpperInvariant()));

    /// <summary>
    /// A loopback URL on this server that streams the trailer as MP4, or null when the server's listening
    /// address isn't known.
    /// </summary>
    public string? GetRemuxUrl(string source)
    {
        var address = server.Features.Get<IServerAddressesFeature>()?.Addresses
            .Select(a => Uri.TryCreate(a.Replace("://+", "://localhost").Replace("://*", "://localhost").Replace("://[::]", "://localhost").Replace("://0.0.0.0", "://localhost"), UriKind.Absolute, out var uri) ? uri : null)
            .OfType<Uri>()
            .OrderBy(u => u.Scheme == Uri.UriSchemeHttp ? 0 : 1)
            .FirstOrDefault();

        if (address == null)
            return null;

        var loopback = new UriBuilder(address) { Host = address.IsLoopback || address.Host == "localhost" ? "127.0.0.1" : address.Host, Path = "" }.Uri;

        return $"{loopback.ToString().TrimEnd('/')}{LANCommander.Custom.Contracts.LapisApi.Routes.Base}{RemuxRoute}?src={Uri.EscapeDataString(source)}&sig={Sign(source)}";
    }

    /// <summary>The ffmpeg to run, or null when none is installed.</summary>
    public static async Task<string?> FindFfmpegAsync(MediaToolService tools)
    {
        var status = await tools.GetFfmpegStatusAsync();

        return status.Installed ? status.Path : null;
    }

    /// <summary>Remuxes the HLS trailer into an MP4 file (moov at the front, for streaming from the server).</summary>
    public async Task RemuxToFileAsync(string ffmpeg, string source, string outputPath, CancellationToken cancellationToken)
    {
        using var process = Start(ffmpeg, source, ["-movflags", "+faststart", "-f", "mp4", "-y", outputPath], redirectOutput: false);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);

        await WaitAsync(process, cancellationToken);

        if (process.ExitCode != 0)
            throw new IOException($"ffmpeg could not remux the trailer (exit {process.ExitCode}): {Tail(await errors)}");
    }

    /// <summary>Streams the HLS trailer as fragmented MP4 to <paramref name="output"/> as ffmpeg produces it.</summary>
    public async Task RemuxToStreamAsync(string ffmpeg, string source, Stream output, CancellationToken cancellationToken)
    {
        using var process = Start(ffmpeg, source, ["-movflags", "frag_keyframe+empty_moov+default_base_moof", "-f", "mp4", "pipe:1"], redirectOutput: true);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);

        try
        {
            await process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken);
            await WaitAsync(process, cancellationToken);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }

        if (process.ExitCode != 0)
            logger.LogWarning("ffmpeg exited {ExitCode} remuxing {Source}: {Errors}", process.ExitCode, source, Tail(await errors));
    }

    static Process Start(string ffmpeg, string source, IEnumerable<string> outputArguments, bool redirectOutput)
    {
        var info = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = redirectOutput,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // ffmpeg's default stream selection takes the highest-resolution video variant and the audio track
        foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-protocol_whitelist", "https,tls,tcp,crypto,data", "-i", source, "-c", "copy", "-bsf:a", "aac_adtstoasc" })
            info.ArgumentList.Add(argument);

        foreach (var argument in outputArguments)
            info.ArgumentList.Add(argument);

        return Process.Start(info) ?? throw new IOException("ffmpeg could not be started.");
    }

    static async Task WaitAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);

            throw;
        }
    }

    static string Tail(string text) => text.Length <= 400 ? text.Trim() : text[^400..].Trim();
}
