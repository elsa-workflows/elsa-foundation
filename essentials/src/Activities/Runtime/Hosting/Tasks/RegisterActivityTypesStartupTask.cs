using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Serialization.Core.Exceptions;
using Elsa.Tasks.Core;
using Microsoft.Extensions.Logging;

namespace Elsa.Activities.Runtime.Tasks;

/// <summary>
/// Startup pass that registers the CLR types which the installed activities take and return in the runtime
/// <see cref="IWellKnownTypeRegistry"/>, under their <see cref="TypeAliasConvention"/> alias, so a complex or enum-typed
/// input resolves to its real CLR type at compile time instead of falling back to <c>object</c>.
/// </summary>
/// <remarks>
/// It runs again on every shell (re)build, so the types of a package that becomes available are picked up with the shell
/// that composes it. A type or alias that is already mapped keeps its mapping, so overlapping with the primitive seed
/// never throws.
/// </remarks>
public sealed class RegisterActivityTypesStartupTask(
    IWellKnownTypeRegistry wellKnownTypeRegistry,
    IActivityRegistry activityRegistry,
    ILogger<RegisterActivityTypesStartupTask> logger) : IStartupTask
{
    public Task ExecuteAsync(CancellationToken cancellationToken)
    {
        foreach (var valueType in activityRegistry.All.SelectMany(registration => registration.ValueTypes))
            TryRegister(valueType);
        return Task.CompletedTask;
    }

    private void TryRegister(Type type)
    {
        // A type reference names the innermost element of a collection, such as Parcel of a list of lists of parcels.
        var elementType = type;
        while (TypeReferenceFactory.Decompose(elementType) is { Kind: not CollectionKind.Single } collection)
            elementType = collection.ElementType;

        // Open generic parameters and similar exotics have no stable FullName-based identity; skip them.
        if (elementType.IsGenericParameter || elementType.ContainsGenericParameters)
            return;

        // A Nullable<T> element (e.g. TimeSpan?/long?) shares its underlying value type's identity for alias
        // purposes. Register the underlying T so it resolves to its reserved/dotted canonical alias; the registry
        // then derives the "T?" nullable companion. Registering Nullable<T> directly would yield a bare "<Alias>?"
        // (e.g. "TimeSpan?") that the reserved-namespace guard rejects, leaving the nullable element unregistered.
        elementType = Nullable.GetUnderlyingType(elementType) ?? elementType;

        var alias = TypeAliasConvention.CanonicalAlias(elementType);

        // A .NET object input or output is the dynamic kind, Any, whose CLR type is JsonElement, seeded by the type
        // descriptors. object itself is never registered (spec 1228 FR-018).
        if (TypeAliasConvention.IsAny(alias))
            return;

        // Already mapped to this exact type (e.g. a primitive seeded earlier, or a re-run): nothing to do.
        if (wellKnownTypeRegistry.TryGetType(alias, out _))
            return;

        // The same CLR type already registered under a (curated) alias: leave that alias as the canonical one.
        if (wellKnownTypeRegistry.TryGetAlias(elementType, out _))
            return;

        try
        {
            wellKnownTypeRegistry.RegisterType(elementType, alias);
        }
        catch (DuplicateTypeAliasException ex)
        {
            // A race with another contributor registered the same alias/type first; tolerate it.
            logger.LogDebug(ex, "Activity type '{Type}' alias '{Alias}' was already registered.", elementType.FullName, alias);
        }
        catch (ReservedAliasNamespaceException ex)
        {
            // Should not happen: convention only yields bare aliases for reserved primitives. Log and skip.
            logger.LogWarning(ex, "Activity type '{Type}' produced reserved bare alias '{Alias}'; skipping.", elementType.FullName, alias);
        }
    }
}
