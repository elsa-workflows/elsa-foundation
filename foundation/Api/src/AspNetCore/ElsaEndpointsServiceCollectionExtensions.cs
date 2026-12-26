using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MinimalEndpoints;

namespace Elsa.Api.AspNetCore;

/// <summary>Registers the endpoint pipeline every Elsa module maps its group onto.</summary>
public static class ElsaEndpointsServiceCollectionExtensions
{
    /// <summary>Installs the JSON header middleware in the application's root services before Build.</summary>
    public static IServiceCollection AddElsaJsonResponseHeaders(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.AspNetCore.Hosting.IStartupFilter, ElsaJsonResponseHeadersStartupFilter>());
        return services;
    }
    /// <summary>
    /// Adds the MinimalEndpoints pipeline configured the way Elsa's published documents expect.
    /// </summary>
    /// <remarks>
    /// Every host that maps an Elsa endpoint group must call this: mapping a group without it throws.
    /// It is idempotent and safe to call from each module's own feature, which is how a composed host
    /// ends up correct without a central registration every module has to remember to be listed in.
    /// <para>
    /// Two deliberate departures from the package's defaults are installed here: Elsa's operation
    /// convention, which owns endpoint naming and the documented authorization responses (see
    /// <see cref="ElsaEndpointConventions.ElsaModuleOperation"/>), and Elsa's fallback problem
    /// writer, which keeps the failure shape owners without their own writer already publish.
    /// </para>
    /// <para>
    /// It also adds one translator for every owner, unkeyed so each owner's own translators are asked
    /// first: a schema write refusal becomes <see cref="SchemaWriteRefusalProblem.For"/>'s 409, which
    /// the owner's problem writer then writes in its own envelope. An unkeyed fault renderer answers
    /// a database outage with <see cref="DatabaseOutageResponse"/>'s 503 for every owner whose own
    /// renderers decline it.
    /// </para>
    /// </remarks>
    public static IServiceCollection AddElsaEndpoints(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Registered before AddMinimalEndpoints, which uses TryAdd: first registration wins, so this
        // is what displaces the package's ProblemDetails default rather than racing it.
        services.TryAddSingleton<IEndpointProblemWriter, ElsaFallbackEndpointProblemWriter>();
        services.AddElsaJsonResponseHeaders();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IEndpointExceptionTranslator, SchemaWriteRefusalTranslator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IEndpointFaultRenderer, DatabaseOutageRenderer>());
        services.AddMinimalEndpoints(options => options.OperationConvention = ElsaEndpointConventions.ElsaModuleOperation);
        return services;
    }
}
