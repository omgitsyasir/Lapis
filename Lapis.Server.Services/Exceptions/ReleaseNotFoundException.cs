using Semver;

namespace Lapis.Server.Services.Exceptions;

public class ReleaseNotFoundException(SemVersion version) : Exception
{
    public readonly SemVersion Version = version;
}