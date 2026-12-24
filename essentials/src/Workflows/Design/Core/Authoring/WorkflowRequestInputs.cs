using System.Reflection;
using Elsa.Activities.Design.Core.Models;
using Elsa.Primitives.Models;

namespace Elsa.Workflows.Design.Core.Authoring;

/// <summary>
/// Turns the request of a workflow written in C# into the workflow's inputs: one for each public property, under the key that
/// <see cref="IWorkflowBuilder{TRequest,TResult}.From{T}"/> reads it by.
/// </summary>
public static class WorkflowRequestInputs
{
    /// <summary>Reads the inputs a start supplies for <paramref name="request"/>.</summary>
    public static IReadOnlyDictionary<string, object?> Read<TRequest>(TRequest request) =>
        Properties(typeof(TRequest)).ToDictionary(property => StableKey.From(property.Name), property => property.GetValue(request), StringComparer.Ordinal);

    /// <summary>The types an app must have registered before it can start a workflow that takes <paramref name="requestType"/>.</summary>
    public static IEnumerable<Type> ValueTypes(Type requestType) =>
        Properties(requestType).Select(property => ElementType(property.PropertyType)).Distinct();

    private static Type ElementType(Type type)
    {
        var (element, kind) = TypeReferenceFactory.Decompose(type);
        return kind == CollectionKind.Single ? Nullable.GetUnderlyingType(type) ?? type : ElementType(element);
    }

    internal static InputDefinition[] Declare(Type requestType)
    {
        var nullability = new NullabilityInfoContext();
        return Properties(requestType).Select(property =>
        {
            var key = StableKey.From(property.Name);
            return new InputDefinition(key, key, TypeReferenceFactory.FromClrType(property.PropertyType, TypeAliasConvention.CanonicalAlias),
                StorageDriverType: null,
                DisplayName: property.Name,
                Category: null,
                IsNullable: false,
                IsRequired: nullability.Create(property).ReadState == NullabilityState.NotNull);
        }).ToArray();
    }

    private static IEnumerable<PropertyInfo> Properties(Type requestType) =>
        requestType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.GetMethod is { IsPublic: true } && property.GetIndexParameters().Length == 0);
}
