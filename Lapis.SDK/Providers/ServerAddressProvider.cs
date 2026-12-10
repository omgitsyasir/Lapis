using System;
using Lapis.SDK.Abstractions;

namespace Lapis.SDK.Providers;

public class ServerAddressProvider(ISettingsProvider settingsProvider) : IServerAddressProvider
{
    public void SetServerAddress(Uri serverAddress)
    {
        settingsProvider.Update(s =>
        {
            s.Authentication.ServerAddress = serverAddress;
        });
    }

    public Uri GetServerAddress() => settingsProvider.CurrentValue.Authentication.ServerAddress;
}