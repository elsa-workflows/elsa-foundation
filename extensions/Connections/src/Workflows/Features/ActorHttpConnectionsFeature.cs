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
    Description = "Applies tenant-owned HTTP Connections with non-refreshable authentication to protected Actor workflow jobs, and to installed activities with a connection input in runs of the host's tenant.",
    DependsOn = new object[] { "Connections", "WorkflowsRuntimeKernelHosting" })]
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
                switch (builder.PrimaryHandler)
                {
                    case HttpClientHandler handler: handler.AllowAutoRedirect = false; break;
                    case SocketsHttpHandler handler: handler.AllowAutoRedirect = false; break;
                }
                builder.AdditionalHandlers.Add(new HttpConnectionRedirectHandler(http.AllowAutoRedirect, http.MaxAutomaticRedirections));
            }));
    }
}
