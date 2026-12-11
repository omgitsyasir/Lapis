using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Drivers.P2P;

namespace Lapis.Launcher.Drivers.Tests.Support;

/// <summary>A running <see cref="P2PDaemon"/> on a <see cref="FakeP2PDaemon"/>, in a scratch folder.</summary>
public sealed class P2PHarness : IAsyncDisposable
{
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "lapis-p2p-tests-" + Guid.NewGuid().ToString("N"));

    public FakeP2PDaemon Fake { get; } = new();

    public P2PDaemon Daemon { get; set; } = null!;

    public P2PService Service { get; set; } = null!;

    public FakeDisk Disk { get; } = new();

    public string BinaryPath => Path.Combine(Folder, P2PBinary.FileName);

    public P2POptions Options(bool createBinary = true, bool requireChecksum = false)
    {
        Directory.CreateDirectory(Folder);

        if (createBinary)
            File.WriteAllText(BinaryPath, "not a real binary");

        return new P2POptions
        {
            HomeDirectory = Path.Combine(Folder, "home"),
            BinaryPath = BinaryPath,
            RequireChecksum = requireChecksum,
            StartTimeout = TimeSpan.FromSeconds(5),
            RestartDelays = [TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20)],
        };
    }

    public static async Task<P2PHarness> RunningAsync(Action<FakeP2PDaemon>? setup = null)
    {
        var harness = new P2PHarness();
        setup?.Invoke(harness.Fake);
        harness.Daemon = new P2PDaemon(harness.Options(), harness.Fake, harness.Fake);
        harness.Service = new P2PService(harness.Daemon, harness.Disk, new P2PServiceOptions { ViewsDirectory = Path.Combine(harness.Folder, "views"), MinimumSpareBytes = 0 });
        await harness.Daemon.StartAsync();
        return harness;
    }

    public async ValueTask DisposeAsync()
    {
        if (Daemon != null)
            await Daemon.DisposeAsync();

        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    public static async Task WaitAsync(Func<bool> condition, int milliseconds = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);

        while (!condition())
        {
            if (DateTime.UtcNow > until)
                throw new TimeoutException("The condition was not met in time.");

            await Task.Delay(10);
        }
    }

    public sealed class FakeDisk : IDiskSpace
    {
        public long? Free { get; set; }

        public long? FreeBytes(string path) => Free;
    }
}
