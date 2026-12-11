#if DEBUG
using Lapis.Launcher.ViewModels.Packaging;

namespace Lapis.Launcher.ViewModels;

public partial class ShellViewModel
{
    /// <summary>
    /// Builds the child view models the way <see cref="InitializeAsync"/> does, but connects to
    /// nothing, imports nothing and loads nothing, so a fixture can fill each page itself. See
    /// <see cref="Fixtures.FixtureContext"/>.
    /// </summary>
    internal void InitializeForFixture()
    {
        InitializeChildren();
        Chat                     = new ChatWindowViewModel(_serviceProvider);
    }
}
#endif
