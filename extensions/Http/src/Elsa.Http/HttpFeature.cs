using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Http.Core.Contracts;
using Elsa.Http.Core.Routing;
using Elsa.Http.Routing;
using Elsa.Http.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
    public void ConfigureServices(IServiceCollection services)
    {
        services
            .AddHttpContextAccessor()
            .AddSingleton<EndpointRoutes>()
            .AddSingleton<IRouteTable, RouteTable>()
            .AddScoped<IHttpContentFactory, TextContentFactory>()
            .AddScoped<IHttpContentFactory, JsonContentFactory>()
            .AddScoped<IHttpContentFactory, XmlContentFactory>()
            .AddScoped<IHttpContentFactory, FormUrlEncodedHttpContentFactory>();

        // Replaceable: register another parser before this feature.
        services.TryAddSingleton<IHttpRequestBodyParser, HttpRequestBodyParser>();
    }
}
