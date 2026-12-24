using CShells.Features;
using Elsa.Activities.Http.Connections;
using Elsa.Activities.Http.Constants;
using Elsa.Activities.Http.Options;
using Elsa.Connections.Http;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using Elsa.Connections.Workflows.Services;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Connections.Workflows.Features;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Connections")]
[ManifestFeatureCategory("Workflows")]
[ShellFeature(
    name: "ActorHttpConnections",
    DisplayName = "Actor HTTP Connections",
    Description = "Applies tenant-owned HTTP Connections with non-refreshable authentication to protected Actor workflow jobs, and tenant-owned HTTP Connections to installed connector activities in runs of the host's tenant.",
    DependsOn = new object[] { "Connections", "WorkflowsRuntimeKernelHosting", "KernelActivitiesHttp" })]
public sealed class ActorHttpConnectionsFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.TryAddScoped<IWorkflowHttpConnectionApplier, ActorHttpConnectionApplicator>();
        // #6396: an installed activity with a connection input (a connector activity) applies its connection through
        // IHttpConnectionApplicator in its run's scope. The kernel host runs it only for a run of the host's own tenant, and
        // masks what it reveals with the scope's IRuntimeSecretMask. Replace, so the unbound default a feature registered
        // first is swapped, and one registered after with TryAdd is not added.
        services.Replace(ServiceDescriptor.Scoped<IHttpConnectionApplicator, HttpConnectionApplicator>());
        // The named client a connector activity creates follows redirects natively on the kernel, which keeps every header
        // but Authorization: an api-key header or query value would go to a redirect's other origin. As
        // AddConnectionsWorkflows() does, its primary handler stops following redirects and HttpConnectionRedirectHandler
        // follows them instead, under the same options, stripping what a connection applied on a cross-origin hop. Post-
        // configured, so it runs after the primary handler KernelActivitiesHttp configures, whichever feature registers first.
        services.PostConfigure<HttpClientFactoryOptions>(HttpActivityConstants.HttpClientName, options =>
            options.HttpMessageHandlerBuilderActions.Add(builder =>
            {
                var http = builder.Services.GetService<IOptions<HttpActivityOptions>>()?.Value ?? new HttpActivityOptions();
                StopFollowingRedirects(builder.PrimaryHandler);
                // A shell that also composes AddConnectionsWorkflows() already has one on this client.
                if (builder.AdditionalHandlers.Any(handler => handler is HttpConnectionRedirectHandler))
                    return;
                builder.AdditionalHandlers.Add(new HttpConnectionRedirectHandler(http.AllowAutoRedirect, http.MaxAutomaticRedirections));
            }));
    }

    // Turns off the redirects the innermost transport follows itself. A primary handler whose transport this cannot reach
    // would keep following redirects with every applied header, so it fails the client build rather than pass silently.
    private static void StopFollowingRedirects(HttpMessageHandler? primary)
    {
        for (var handler = primary; handler is not null; handler = (handler as DelegatingHandler)?.InnerHandler)
        {
            switch (handler)
            {
                case HttpClientHandler client: client.AllowAutoRedirect = false; return;
                case SocketsHttpHandler sockets: sockets.AllowAutoRedirect = false; return;
            }
        }

        throw new InvalidOperationException(
            $"The '{HttpActivityConstants.HttpClientName}' client's primary handler '{primary?.GetType().FullName}' is not an HttpClientHandler " +
            "or SocketsHttpHandler, nor wraps one, so ActorHttpConnections cannot stop it following redirects with a connection's credentials.");
    }
}
