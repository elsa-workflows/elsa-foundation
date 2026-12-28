using Elsa.Actors.Core;
using Elsa.Actors.Hosting;

namespace Elsa.Workflows.Engine.Hosting;

/// <summary>Binds the workflow engine to the same configured tenant as the embedded actor host.</summary>
public static class EmbeddedTenant
{
    /// <inheritdoc cref="EmbeddedActorTenant.Bind"/>
    public static BoundScope Bind(string configuredTenant) => EmbeddedActorTenant.Bind(configuredTenant);

    /// <inheritdoc cref="EmbeddedActorTenant.Isolate"/>
    public static BoundScope Isolate(BoundScope configured, string purpose) => EmbeddedActorTenant.Isolate(configured, purpose);
}
