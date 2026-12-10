using Lapis.Server.Services.Providers.Metadata;

namespace Lapis.Server.Services.Abstractions;

/// <summary>
/// Supplies metadata providers from outside this assembly, such as those plugins add, for
/// <see cref="MetadataService"/> to list alongside the built-in ones.
/// </summary>
public interface IMetadataProviderSource
{
    IEnumerable<IMetadataProvider> GetProviders();
}
