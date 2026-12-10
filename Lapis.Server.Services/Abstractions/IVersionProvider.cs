using Lapis.Server.Services.Models;
using Lapis.Server.Settings.Enums;
using Semver;

namespace Lapis.Server.Services.Abstractions;

public interface IVersionProvider
{
    SemVersion GetCurrentVersion();
    ReleaseChannel GetReleaseChannel(SemVersion version);
}