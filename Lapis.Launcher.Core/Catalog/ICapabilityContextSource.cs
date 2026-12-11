namespace Lapis.Launcher.Core.Catalog;

/// <summary>What's reachable now (server, peers, save backups), for <see cref="GameCapabilities.For"/>.</summary>
public interface ICapabilityContextSource
{
    CapabilityContext Current { get; }

    /// <summary>Raised when <see cref="Current"/> changes, on any thread.</summary>
    event EventHandler? Changed;
}

/// <summary>A fixed context: tests, and hosts with nothing to report.</summary>
public sealed class FixedCapabilityContext(CapabilityContext context) : ICapabilityContextSource
{
    public CapabilityContext Current { get; set; } = context;

    public event EventHandler? Changed;

    public void Set(CapabilityContext context)
    {
        Current = context;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
