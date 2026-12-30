using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Elsa.Api.AspNetCore;

/// <summary>Ends a response that has no end of its own, such as a live feed.</summary>
public static class LiveStreamExtensions
{
    /// <summary>
    /// Cancels when the client goes away or the host begins to stop. Without the latter an open feed keeps a stopping host
    /// waiting for a request that never finishes. The client connects again, to another host.
    /// </summary>
    public static CancellationTokenSource CreateLiveStreamSource(this HttpContext context) =>
        CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted,
            context.RequestServices.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? default);
}
