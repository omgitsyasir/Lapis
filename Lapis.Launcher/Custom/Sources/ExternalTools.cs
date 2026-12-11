using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Lapis.Launcher.Records;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Sources;

/// <summary>The player's external tools, kept in lapis.db (<c>sources:external-tools</c>).</summary>
public sealed class ExternalToolStore(LapisStore store, ILogger<ExternalToolStore>? logger = null) : IExternalToolSource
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
