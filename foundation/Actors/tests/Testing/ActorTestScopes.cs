using Elsa.Actors.Core;

namespace Elsa.Actors.Testing;

/// <summary>Issues distinct tenant bindings for in-process actor conformance tests.</summary>
public static class ActorTestScopes
{
    public static BoundScope Bind(string tenant) => new(tenant);
}
