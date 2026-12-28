using Elsa.Actors.Core;
using Elsa.Actors.Testing;

namespace Elsa.Workflows.Engine.Testing;

/// <summary>Creates distinct trusted bindings for in-process contract fixtures.</summary>
public static class ContractScopes
{
    public static BoundScope Bind(string tenant) => ActorTestScopes.Bind(tenant);

    /// <summary>The longest tenant that the engine takes, so that a check also proves that every id fits its column.</summary>
    public static string LongestTenant(string name) => name.PadRight(64, 'x');
}
