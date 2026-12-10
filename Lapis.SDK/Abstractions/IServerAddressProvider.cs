using System;

namespace Lapis.SDK.Abstractions;

public interface IServerAddressProvider
{
    void SetServerAddress(Uri serverAddress);
    Uri GetServerAddress();
}