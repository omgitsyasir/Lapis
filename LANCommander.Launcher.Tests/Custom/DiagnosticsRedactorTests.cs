using System;
using System.IO;
using System.Linq;
using LANCommander.Custom.Contracts;
using LANCommander.Launcher.Custom.Diagnostics;
using Xunit;

namespace LANCommander.Launcher.Tests.Custom;

public class DiagnosticsRedactorTests
{
    [Fact]
    public void YamlSecretsAreRemovedAndTheRestKept()
    {
        var yaml = """
            Authentication:
              ServerAddress: http://lan.local:1337
              Token:
                AccessToken: abc.def.ghi
                RefreshToken: secret-refresh
              OfflineModeEnabled: false
            Database:
              ConnectionString: Data Source=LANCommander.db;Password=hunter2
            Plugins:
              Sources:
                - Url: https://feed.example/v3/index.json
                  Password: feedpass
                  ApiKey: ''
            """;

        var redacted = DiagnosticsRedactor.RedactYaml(yaml);

        Assert.DoesNotContain("abc.def.ghi", redacted);
        Assert.DoesNotContain("secret-refresh", redacted);
        Assert.DoesNotContain("hunter2", redacted);
        Assert.DoesNotContain("feedpass", redacted);
        Assert.Contains("ServerAddress: http://lan.local:1337", redacted);
        Assert.Contains("OfflineModeEnabled: false", redacted);
        Assert.Contains("Url: https://feed.example/v3/index.json", redacted);
        Assert.Contains("ApiKey: ''", redacted);
    }

    [Fact]
    public void LogSecretsAndTheHomeFolderAreRemoved()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var log = $$"""
            Authorization: Bearer eyJhbGciOi.eyJzdWIiOi.c2lnbmF0dXJl
            GET /api/Saves?access_token=topsecret&gameId=1
            {"password": "p@ss", "user": "player"}
            Installing to {{Path.Combine(home, "Games", "Doom")}}
            """;

        var redacted = DiagnosticsRedactor.RedactText(log);

        Assert.DoesNotContain("eyJhbGciOi", redacted);
        Assert.DoesNotContain("topsecret", redacted);
        Assert.DoesNotContain("p@ss", redacted);
        Assert.Contains("gameId=1", redacted);
        Assert.Contains("\"user\": \"player\"", redacted);

        if (home.Length > 3)
            Assert.DoesNotContain(home, redacted, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OnlyTheNewestLogsGoIn()
    {
        var root = Path.Combine(Path.GetTempPath(), $"lapis-diag-{Guid.NewGuid():N}");
        var logs = Directory.CreateDirectory(Path.Combine(root, "Logs"));

        try
        {
            for (var i = 0; i < DiagnosticsBundle.MaxLogFiles + 3; i++)
            {
                var file = Path.Combine(logs.FullName, $"launcher-{i}.log");
                File.WriteAllText(file, "line");
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(i));
            }

            var picked = DiagnosticsBundle.RecentLogs(root).Select(f => f.Name).ToList();

            Assert.Equal(DiagnosticsBundle.MaxLogFiles, picked.Count);
            Assert.Equal($"launcher-{DiagnosticsBundle.MaxLogFiles + 2}.log", picked[0]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BundleNameAndVersionLine()
    {
        Assert.Equal("lapis-diagnostics-20261207-153000.zip", DiagnosticsBundle.SuggestedFileName(new DateTime(2026, 12, 7, 15, 30, 0)));
        Assert.StartsWith("Lapis v", LapisVersionInfo.Display);
        Assert.Contains("(based on LANCommander v", LapisVersionInfo.Display);
    }
}
