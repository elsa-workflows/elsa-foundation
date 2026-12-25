using CShells;
using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Http.Core.Contracts;
using Elsa.Http.Core.Models;
using Elsa.Http.Core.Options;
using Elsa.Http.Options;
using Elsa.Http.Services;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Http;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("HTTP")]
[ManifestFeatureCategory("Infrastructure")]
[ShellFeature(
    name: "Http",
    DisplayName = "HTTP",
    Description = "Provides HTTP routing, request body parsing and response content."
)]
public class HttpFeature : IShellFeature
{
    private readonly ShellFeatureContext _context;

    public HttpFeature(ShellFeatureContext context)
    {
        _context = context;
    }

    public void ConfigureServices(IServiceCollection services)
    {
        // Register in the child shell, after CShells has composed root endpoint sources into that shell. This
        // keeps Foundation Host independent of Elsa.Http while allowing the adapter to see the real manifest.
        services.TryAddScoped<IHttpRouteManifestProvider>(serviceProvider =>
        {
            var shellSettings = serviceProvider.GetService<ShellSettings>();
            return shellSettings is null
                ? new EmptyHttpRouteManifestProvider()
                : new AspNetCoreHttpRouteManifestProvider(
                    serviceProvider.GetServices<EndpointDataSource>(),
                    shellSettings);
        });
        services.TryAddSingleton<RouteTableState>();

        // Stamp the per-shell ownership discriminator. The child provider's RouteTableState singleton owns route
        // authority and synchronization; this value is diagnostic identity, not a process-global cache key.
        var shellDiscriminator = _context.Settings.Id.ToString();
        services.Configure<RouteTableOptions>(o => o.ShellDiscriminator = shellDiscriminator);

        services
            .AddHttpContextAccessor()
            .AddScoped<IRouteTable>(serviceProvider => new RouteTable(
                serviceProvider.GetRequiredService<RouteTableState>(),
                serviceProvider.GetRequiredService<ILogger<RouteTable>>(),
                serviceProvider.GetService<IOptions<RouteTableOptions>>(),
                serviceProvider.GetService<IHttpRouteManifestProvider>(),
                serviceProvider.GetService<IOptions<HttpRoutePublicationOptions>>()))
            .AddSingleton<IRouteMatcher, RouteMatcher>()
            .AddScoped<IHttpContentFactory, TextContentFactory>()
            .AddScoped<IHttpContentFactory, JsonContentFactory>()
            .AddScoped<IHttpContentFactory, XmlContentFactory>()
            .AddScoped<IHttpContentFactory, FormUrlEncodedHttpContentFactory>();

        // Replaceable: register another parser before this feature.
        services.TryAddSingleton<IHttpRequestBodyParser, HttpRequestBodyParser>();
    }

    private sealed class EmptyHttpRouteManifestProvider : IHttpRouteManifestProvider
    {
        public IEnumerable<HttpRouteData> GetRoutes() => [];
    }
}
