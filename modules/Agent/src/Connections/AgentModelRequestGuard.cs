using System.Net;
using Elsa.Connections.Core.Types;

namespace Elsa.Agent.Connections;

/// <summary>Lets only requests to the connection's own endpoint through, and asks for permission right before each one is sent.</summary>
internal sealed class AgentModelRequestGuard(Uri endpoint, AllowedHostsPolicy hosts, Func<CancellationToken, ValueTask> authorize, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var uri = request.RequestUri;
        if (uri is null || uri.Scheme != endpoint.Scheme || uri.IdnHost != endpoint.IdnHost || uri.Port != endpoint.Port ||
            !hosts.Allows(uri) || uri.UserInfo.Length != 0 || request.Method != HttpMethod.Post)
            throw AgentConnectionProfile.Unavailable();
        request.Version = HttpVersion.Version11;
        request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
        request.Headers.ExpectContinue = false;
        await authorize(cancellationToken);
        return await base.SendAsync(request, cancellationToken);
    }
}
