using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Sources;

/// <summary>
/// A program the player set up in Settings → Sources to run for a Discover game (an installer, a script).
/// <see cref="Arguments"/> is split like a command line first, then each piece gets the placeholders
/// (<see cref="ExternalToolArguments"/>), so a title with spaces or quotes stays one argument.
/// </summary>
public sealed record ExternalTool
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = "";

    /// <summary>The program or script to run.</summary>
    public string Command { get; init; } = "";

    public string Arguments { get; init; } = "";

    /// <summary>The folder it runs in; empty for the game's install folder (created first).</summary>
    public string? WorkingDirectory { get; init; }

    public bool Enabled { get; init; } = true;

    /// <summary>Null when it can be run, else why not.</summary>
    public string? Problem()
    {
        if (string.IsNullOrWhiteSpace(Name))
            return "Give the tool a name.";

        if (string.IsNullOrWhiteSpace(Command))
            return "Choose the program or script to run.";

        if (Path.IsPathRooted(Command) && !File.Exists(Command))
            return $"'{Command}' doesn't exist.";

        return ExternalToolArguments.SplitProblem(Arguments);
    }
}

/// <summary>The values a tool's arguments can use.</summary>
public sealed record ExternalToolContext(int AppId, string Title, string InstallRoot)
{
    /// <summary>The game's own folder under the install root: its title made safe for a folder name.</summary>
    public string InstallDir => Path.Combine(InstallRoot, ExternalToolArguments.SafeFolderName(Title, AppId));
}

/// <summary>Placeholders (<c>{appId}</c>, <c>{title}</c>, <c>{installDir}</c>, <c>{installRoot}</c>) and command-line splitting.</summary>
public static class ExternalToolArguments
{
    public static readonly IReadOnlyList<string> Placeholders = ["{appId}", "{title}", "{installDir}", "{installRoot}"];

    /// <summary>The arguments as separate values: split first, placeholders filled in each piece.</summary>
    public static IReadOnlyList<string> Expand(string arguments, ExternalToolContext context)
        => Split(arguments).Select(piece => Fill(piece, context)).ToList();

    public static string Fill(string text, ExternalToolContext context)
        => text
            .Replace("{appId}", context.AppId.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{title}", context.Title, StringComparison.OrdinalIgnoreCase)
            .Replace("{installDir}", context.InstallDir, StringComparison.OrdinalIgnoreCase)
            .Replace("{installRoot}", context.InstallRoot, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Splits like a command line: spaces separate pieces, double quotes group (and are removed), <c>\"</c> is a
    /// literal quote.
    /// </summary>
    public static IReadOnlyList<string> Split(string? arguments)
    {
        var pieces = new List<string>();

        if (string.IsNullOrWhiteSpace(arguments))
            return pieces;

        var current = new StringBuilder();
        var quoted = false;
        var any = false;

        for (var i = 0; i < arguments.Length; i++)
        {
            var c = arguments[i];

            if (c == '\\' && i + 1 < arguments.Length && arguments[i + 1] == '"')
            {
                current.Append('"');
                any = true;
                i++;
            }
            else if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any)
                    pieces.Add(current.ToString());

                current.Clear();
                any = false;
            }
            else
            {
                current.Append(c);
                any = true;
            }
        }

        if (any)
            pieces.Add(current.ToString());

        return pieces;
    }

    public static string? SplitProblem(string? arguments)
        => (arguments?.Replace("\\\"", "").Count(c => c == '"') ?? 0) % 2 == 1 ? "A quote in the arguments isn't closed." : null;

    /// <summary>A title as a folder name: characters no file system takes dropped, trimmed, never empty.</summary>
    public static string SafeFolderName(string title, int appId)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var name = new string(title.Where(c => !invalid.Contains(c) && !char.IsControl(c)).ToArray()).Trim().TrimEnd('.').Trim();

        return name.Length == 0 || name is "." or ".." ? $"app-{appId}" : name;
    }
}

/// <summary>The player's external tools, kept in lapis.db (<c>sources:external-tools</c>).</summary>
public sealed class ExternalToolStore(LapisStore store, ILogger<ExternalToolStore>? logger = null)
{
    private const string Key = "sources:external-tools";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public event Action? Changed;

    public IReadOnlyList<ExternalTool> List()
    {
        try
        {
            return store.Get(Key) is { } json ? JsonSerializer.Deserialize<List<ExternalTool>>(json, Json) ?? [] : [];
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Sources] The external tools couldn't be read");
            return [];
        }
    }

    /// <summary>The tools Discover offers: enabled, and able to run.</summary>
    public IReadOnlyList<ExternalTool> Available() => List().Where(t => t.Enabled && t.Problem() == null).ToList();

    public ExternalTool Save(ExternalTool tool)
    {
        var tools = List().Where(t => t.Id != tool.Id).ToList();
        var index = List().ToList().FindIndex(t => t.Id == tool.Id);

        if (index >= 0 && index <= tools.Count)
            tools.Insert(index, tool);
        else
            tools.Add(tool);

        Write(tools);
        return tool;
    }

    public bool Remove(Guid id)
    {
        var tools = List().ToList();

        if (tools.RemoveAll(t => t.Id == id) == 0)
            return false;

        Write(tools);
        return true;
    }

    private void Write(List<ExternalTool> tools)
    {
        store.Set(Key, JsonSerializer.Serialize(tools, Json));
        Changed?.Invoke();
    }
}
