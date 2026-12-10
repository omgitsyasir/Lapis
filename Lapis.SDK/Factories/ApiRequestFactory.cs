using System;
using System.Net.Http;
using Lapis.SDK.Abstractions;
using Lapis.SDK.Helpers;
using Lapis.SDK.Models;
using Lapis.SDK.Services;
using Microsoft.Extensions.Options;

namespace Lapis.SDK.Factories;

public class ApiRequestFactory(
    HttpClient httpClient,
    ITokenProvider tokenProvider,
    ISettingsProvider settingsProvider,
    AuthenticationSession authenticationSession)
{
    public ApiRequestBuilder Create()
    {
        return new ApiRequestBuilder(httpClient, tokenProvider, settingsProvider, authenticationSession);
    }
}