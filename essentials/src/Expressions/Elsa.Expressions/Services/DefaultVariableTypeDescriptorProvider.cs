using System.Text.Json;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;

namespace Elsa.Expressions.Services;

/// <summary>
/// Contributes the framework's built-in primitive <see cref="TypeDescriptor"/>s, keyed by bare aliases
/// (the reserved framework namespace). These are both the selectable picker entries (design-time) and,
/// via the seeding startup task, the resolvable alias↔CLR-type set (runtime).
/// </summary>
internal sealed class DefaultVariableTypeDescriptorProvider : IVariableTypeDescriptorProvider
{
    private const string Category = "Primitives";
    private static readonly IReadOnlySet<CollectionKind> CollectionKinds = new HashSet<CollectionKind>(Enum.GetValues<CollectionKind>());
    private static readonly IReadOnlySet<string> JsonStorage = new HashSet<string>(StringComparer.Ordinal) { "elsa.json" };

    private static readonly TypeDescriptor[] Descriptors =
    [
        Descriptor("String", typeof(string), "String", "text"),
        Descriptor("Boolean", typeof(bool), "Boolean", "checkbox"),
        Descriptor("Int32", typeof(int), "Integer", "number"),
        Descriptor("Int64", typeof(long), "Long", "number"),
        Descriptor("Double", typeof(double), "Double", "number"),
        Descriptor("Decimal", typeof(decimal), "Decimal", "number"),
        Descriptor("DateTime", typeof(DateTime), "Date/Time", "date"),
        Descriptor("DateTimeOffset", typeof(DateTimeOffset), "Date/Time Offset", "date"),
        Descriptor("TimeSpan", typeof(TimeSpan), "Duration", "text"),
        Descriptor("Guid", typeof(Guid), "GUID", "text"),
        // Stored as ISO 8601 text: "2026-10-28", "09:15:00" (spec 1228 FR-020).
        Descriptor("DateOnly", typeof(DateOnly), "Date", "date"),
        Descriptor("TimeOnly", typeof(TimeOnly), "Time of day", "text"),
        // The dynamic kind: any valid JSON value, shown as JSON. It replaces Object, which mapped to .NET object
        // (spec 1228 FR-017, FR-018). JsonElement keeps its full .NET name for activities that declare it; the type
        // registry resolves that name to the same CLR type.
        Descriptor(TypeAliasConvention.AnyAlias, typeof(JsonElement), "JSON", "json"),
        // A file with its bytes inline as Base64, shown as JSON (spec 1247 D1).
        Descriptor(WorkflowFile.Alias, typeof(WorkflowFile), "File", "json")
    ];

    /// <inheritdoc />
    public IEnumerable<TypeDescriptor> GetDescriptors() => Descriptors;

    // Every authored member accepts null whatever its type (ADR 0045 §2), so every built-in type supports it.
    private static TypeDescriptor Descriptor(string alias, Type type, string displayName, string editor) =>
        new(alias, type, displayName, Category, editor, CollectionKinds, true, true, JsonStorage);
}
