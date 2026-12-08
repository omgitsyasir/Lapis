using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Developer;

/// <summary>
/// The verbose bridge, launch and sync log: each line is written only while
/// <see cref="LapisDeveloperOptions.IsVerbose"/>, tagged so <see cref="DevLogProvider"/> files it under
/// <c>[Bridge]</c>, <c>[Launch]</c> or <c>[Sync]</c>. Goes to the log files too. Callers check
/// <see cref="IsVerbose"/> before building an expensive message.
/// </summary>
public sealed class LapisDevTrace(ILogger<LapisDevTrace> logger, LapisDeveloperOptions? options = null)
{
    /// <summary>Longest raw payload written to the log; the rest is cut.</summary>
    public const int MaxPayloadLength = 4000;

    public bool IsVerbose => options?.IsVerbose == true;

    public void Bridge(string message) => Write(DevLogCategory.Bridge, message);

    public void Launch(string message) => Write(DevLogCategory.Launch, message);

    public void Sync(string message) => Write(DevLogCategory.Sync, message);

    public void Write(DevLogCategory category, string message)
    {
        if (IsVerbose)
            logger.LogInformation("[{Category}] {Message}", category, message);
    }

    /// <summary>A raw payload for the log: one line per line, cut at <see cref="MaxPayloadLength"/>.</summary>
    public static string Clip(string text)
        => text.Length > MaxPayloadLength ? text[..MaxPayloadLength] + $"... ({text.Length - MaxPayloadLength} more characters)" : text;
}
