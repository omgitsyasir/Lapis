using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace LANCommander.Launcher.Custom.CloudSync;

/// <summary>
/// Passes every request through unchanged and reports save transfers to the <see cref="CloudSyncTracker"/>.
/// The SDK retries save transfers and swallows the final failure, so the HTTP result is the only place
/// that failure can be seen without changing the SDK.
/// </summary>
public sealed class SaveTransferObserverHandler(CloudSyncTracker tracker) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var transfer = SaveTransfer.TryParse(request);

        if (transfer is null)
            return await base.SendAsync(request, cancellationToken);

        tracker.TransferStarted(transfer);

        try
        {
            var response = await base.SendAsync(request, cancellationToken);

            // A 404 on "latest" means the server has no save yet, which is nothing to download
            var succeeded = response.IsSuccessStatusCode
                || (transfer.Kind == SaveTransferKind.Download && response.StatusCode == HttpStatusCode.NotFound);

            tracker.TransferCompleted(transfer, succeeded);

            return response;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            tracker.TransferCompleted(transfer, null);
            throw;
        }
        catch
        {
            tracker.TransferCompleted(transfer, false);
            throw;
        }
    }
}
