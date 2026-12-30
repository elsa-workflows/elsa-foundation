using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Elsa.Primitives.Models;

/// <summary>
/// The single, shared alias convention applied identically by the type registry
/// (<c>Elsa.Serialization.SystemText.WellKnownTypeRegistry</c>), the activity registration and the metadata-only shape
/// reader. It is the one place that decides "what stored token represents this CLR type" so they cannot drift.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>For framework primitives / common BCL value types: the reserved bare BCL alias (<c>String</c>,
///   <c>Int32</c>, <c>Boolean</c>, <c>DateTime</c>, <c>Guid</c>, …). <c>System.Object</c> is the dynamic kind,
///   <c>Any</c>: any valid JSON value (spec 1228 FR-017).</item>
///   <item>For every other type: its namespace-qualified <see cref="Type.FullName"/>. Closed generic
///   names can include the assembly identities of their arguments. An assembly can retain earlier names
///   in those aliases through its metadata. A type without a namespace gets the prefix <c>global.</c>.
///   (<see cref="MemberInfo.Name"/> is used only in the degenerate case where
///   <see cref="Type.FullName"/> is null, e.g. open generic parameters.)</item>
/// </list>
/// <para>
/// Name comparisons and assembly metadata reads work on types loaded in a <c>MetadataLoadContext</c>.
/// </para>
/// </remarks>
public static class TypeAliasConvention
{
    private static readonly ConditionalWeakTable<Assembly, StoredIdentity> StoredIdentities = new();

    /// <summary>
    /// The canonical <c>{FullName → bare alias}</c> map for framework primitives and common BCL value types.
    /// This is the single source of truth for the reserved bare-alias set; the runtime registry derives its
    /// reserved-alias guard set from <see cref="ReservedBareAliases"/> below.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> PrimitiveAliasesByFullName = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Reference primitives.
        ["System.String"] = "String",
        // System.Object is the dynamic kind: any valid JSON value, never a live .NET object (spec 1228 FR-018).
        ["System.Object"] = AnyAlias,
        // Integral types.
        ["System.Byte"] = "Byte",
        ["System.SByte"] = "SByte",
        ["System.Int16"] = "Int16",
        ["System.UInt16"] = "UInt16",
        ["System.Int32"] = "Int32",
        ["System.UInt32"] = "UInt32",
        ["System.Int64"] = "Int64",
        ["System.UInt64"] = "UInt64",
        ["System.Char"] = "Char",
        // Floating point / numeric.
        ["System.Single"] = "Single",
        ["System.Double"] = "Double",
        ["System.Decimal"] = "Decimal",
        // Logical.
        ["System.Boolean"] = "Boolean",
        // Common framework value types.
        ["System.DateTime"] = "DateTime",
        ["System.DateTimeOffset"] = "DateTimeOffset",
        ["System.TimeSpan"] = "TimeSpan",
        ["System.Guid"] = "Guid",
        // Dates and times of day without the rest, stored as ISO 8601 text (spec 1228 FR-020).
        ["System.DateOnly"] = "DateOnly",
        ["System.TimeOnly"] = "TimeOnly",
        // A file held as a durable value, its bytes inline as Base64 (spec 1247 D1).
        ["Elsa.Primitives.Models.WorkflowFile"] = WorkflowFile.Alias
    };

    /// <summary>
    /// The canonical set of bare (non-dotted) aliases the framework owns (the BCL primitive aliases).
    /// Module-contributed types must use dotted aliases. Single-sourced from
    /// <see cref="PrimitiveAliasesByFullName"/> so the reserved set and the primitive map cannot diverge.
    /// </summary>
    public static readonly IReadOnlySet<string> ReservedBareAliases =
        new HashSet<string>(PrimitiveAliasesByFullName.Values, StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, Type> BuiltInTypes = PrimitiveAliasesByFullName
        .Where(entry => entry.Value != AnyAlias)
        .ToDictionary(entry => entry.Value, entry => Type.GetType(entry.Key, throwOnError: true)!, StringComparer.Ordinal);

    /// <summary>
    /// The alias of the dynamic kind: any valid JSON value. Studio shows it as JSON (spec 1228 FR-017).
    /// </summary>
    public const string AnyAlias = "Any";

    /// <summary>
    /// The older names of the dynamic kind, which read as <see cref="AnyAlias"/> when a definition loads
    /// (spec 1228 FR-018).
    /// </summary>
    private static readonly IReadOnlySet<string> AnyAliasNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        AnyAlias,
        "Object",
        "System.Object",
        "Elsa.Any"
    };

    /// <summary>
    /// Returns the alias a stored <paramref name="alias"/> reads as: <c>Object</c>, <c>System.Object</c> and
    /// <c>Elsa.Any</c> read as <see cref="AnyAlias"/> (a nullable suffix is kept); every other alias reads as itself
    /// (spec 1228 FR-018).
    /// </summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(alias))]
    public static string? ReadAlias(string? alias)
    {
        if (alias is null)
            return null;

        var nullable = alias.EndsWith('?');
        var name = nullable ? alias[..^1] : alias;
        if (!AnyAliasNames.Contains(name) || StringComparer.Ordinal.Equals(name, AnyAlias))
            return alias;

        return nullable ? AnyAlias + "?" : AnyAlias;
    }

    /// <summary>
    /// Whether <paramref name="alias"/> is <see cref="AnyAlias"/> or one of the older names that read as it, nullable or
    /// not. Unlike <see cref="IsDynamicKind"/>, the .NET JSON types an activity declares (<c>JsonElement</c>,
    /// <c>JsonNode</c>) are not <c>Any</c>: they keep their own CLR type.
    /// </summary>
    public static bool IsAny(string? alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
            return false;

        return AnyAliasNames.Contains(WithoutNullableSuffix(alias));
    }

    /// <summary>
    /// The names of the dynamic kind: any valid JSON value. <c>Any</c> is its alias; <c>Object</c>,
    /// <c>System.Object</c> and <c>Elsa.Any</c> are older names for it, and <c>JsonElement</c> and <c>JsonNode</c>
    /// are the .NET types an activity declares to hold it. <c>JsonObject</c> and <c>JsonArray</c> are not in the set:
    /// they hold JSON of one shape only.
    /// </summary>
    private static readonly IReadOnlySet<string> DynamicKindNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Any",
        "Elsa.Any",
        "Object",
        "System.Object",
        "JsonElement",
        "System.Text.Json.JsonElement",
        "JsonNode",
        "System.Text.Json.Nodes.JsonNode"
    };

    /// <summary>
    /// Whether <paramref name="alias"/> names the dynamic kind (spec 1228 FR-021): <c>Any</c>, one of its older names,
    /// or <c>JsonElement</c>/<c>JsonNode</c> by their short or full .NET names, nullable or not. Publication treats all
    /// of them as one kind when it compares a declared type with an input's. <c>JsonObject</c> and <c>JsonArray</c> are
    /// not the dynamic kind: they accept it and check the shape at run time.
    /// </summary>
    public static bool IsDynamicKind(string? alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
            return false;

        return DynamicKindNames.Contains(WithoutNullableSuffix(alias));
    }

    /// <summary>
    /// The .NET type that a value of a built-in type is read as, nullable or not: <c>int?</c> for <c>Int32?</c>, and
    /// <see cref="JsonElement"/> for the dynamic kind. Null for the alias of any other type.
    /// </summary>
    public static Type? FindBuiltInType(string alias)
    {
        var type = IsDynamicKind(alias) ? typeof(JsonElement) : BuiltInTypes.GetValueOrDefault(WithoutNullableSuffix(alias));
        return type is { IsValueType: true } && alias.EndsWith('?') ? typeof(Nullable<>).MakeGenericType(type) : type;
    }

    /// <summary>The .NET JSON types that hold JSON of one shape only, by short and full name.</summary>
    private static readonly IReadOnlyDictionary<string, DeclaredJsonShape> ShapedJsonNames = new Dictionary<string, DeclaredJsonShape>(StringComparer.OrdinalIgnoreCase)
    {
        ["JsonObject"] = DeclaredJsonShape.Object,
        ["System.Text.Json.Nodes.JsonObject"] = DeclaredJsonShape.Object,
        ["JsonArray"] = DeclaredJsonShape.Array,
        ["System.Text.Json.Nodes.JsonArray"] = DeclaredJsonShape.Array,
        ["JsonValue"] = DeclaredJsonShape.SingleValue,
        ["System.Text.Json.Nodes.JsonValue"] = DeclaredJsonShape.SingleValue
    };

    /// <summary>
    /// The framework value types whose JSON is always a string, a number or a boolean, by short and full .NET name.
    /// </summary>
    private static readonly IReadOnlySet<string> SingleValueNames = PrimitiveAliasesByFullName
        .Where(entry => entry.Value is not (AnyAlias or WorkflowFile.Alias))
        .SelectMany(entry => new[] { entry.Key, entry.Value })
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="alias"/> names a JSON container of one shape: <c>JsonObject</c> or <c>JsonArray</c>, by
    /// short or full .NET name, nullable or not. Such an input accepts the dynamic kind at publish and checks the shape
    /// at run time (spec 1228 FR-021).
    /// </summary>
    public static bool IsShapedJson(string? alias) =>
        NamedJsonShape(alias) is DeclaredJsonShape.Object or DeclaredJsonShape.Array;

    /// <summary>
    /// Whether <paramref name="alias"/> names JSON itself, of any shape or of one: the dynamic kind, <c>JsonObject</c>,
    /// <c>JsonArray</c> or <c>JsonValue</c>.
    /// </summary>
    public static bool IsJson(string? alias) => IsDynamicKind(alias) || NamedJsonShape(alias) is not null;

    /// <summary>
    /// The JSON shape a declared type always has, read from the declaration alone (spec 1228 FR-021a). It is
    /// <see cref="DeclaredJsonShape.Unknown"/> for the dynamic kind, and for any other registered type, whose converter
    /// decides its JSON.
    /// </summary>
    public static DeclaredJsonShape JsonShapeOf(string alias, CollectionKind collectionKind) => collectionKind switch
    {
        CollectionKind.Dictionary => DeclaredJsonShape.Object,
        CollectionKind.Array or CollectionKind.List or CollectionKind.HashSet => DeclaredJsonShape.Array,
        _ => NamedJsonShape(alias) ??
             (SingleValueNames.Contains(WithoutNullableSuffix(alias)) ? DeclaredJsonShape.SingleValue : DeclaredJsonShape.Unknown)
    };

    private static DeclaredJsonShape? NamedJsonShape(string? alias) =>
        alias is not null && ShapedJsonNames.TryGetValue(WithoutNullableSuffix(alias), out var shape) ? shape : null;

    private static string WithoutNullableSuffix(string alias)
    {
        var name = alias.Trim();
        return name.EndsWith('?') ? name[..^1] : name;
    }

    /// <summary>
    /// Returns the canonical alias for <paramref name="type"/>: the reserved bare alias for a known
    /// primitive/common value type, otherwise its namespace-qualified type name with any stored identity
    /// retained across an assembly rename. Reflection-only safe.
    /// </summary>
    public static string CanonicalAlias(Type type)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition().FullName == "System.Nullable`1")
            return $"{CanonicalAlias(type.GetGenericArguments()[0])}?";

        var fullName = type.FullName;

        if (fullName is not null && PrimitiveAliasesByFullName.TryGetValue(fullName, out var bareAlias))
            return bareAlias;

        if (fullName is null)
            return type.Name;

        fullName = RetainStoredClrName(type, fullName);
        // Bare aliases are reserved for the primitives, so a class without a namespace, as in a top-level Program.cs, gets a dotted one.
        return fullName.Contains('.') ? fullName : $"global.{fullName}";
    }

    private static string RetainStoredClrName(Type type, string fullName)
    {
        if (type.GetElementType() is { } element)
            return RetainStoredClrName(element, fullName);

        if (type.IsConstructedGenericType)
        {
            var nextArgumentIndex = 0;
            foreach (var argument in type.GetGenericArguments())
            {
                if (argument.FullName is not { } argumentName || argument.AssemblyQualifiedName is not { } qualifiedName)
                    continue;

                var argumentStart = fullName.IndexOf($"[{qualifiedName}]", nextArgumentIndex, StringComparison.Ordinal);
                if (argumentStart < 0)
                    continue;

                var storedName = RetainStoredClrName(argument, argumentName);
                var assemblySuffix = qualifiedName[argumentName.Length..];
                if (Identity(argument.Assembly).AssemblyName is { } storedAssembly)
                {
                    var assemblyPrefix = $", {argument.Assembly.GetName().Name}";
                    if (assemblySuffix.StartsWith(assemblyPrefix + ",", StringComparison.Ordinal))
                        assemblySuffix = $", {storedAssembly}{assemblySuffix[assemblyPrefix.Length..]}";
                }

                var storedArgument = storedName + assemblySuffix;
                var nameStart = argumentStart + 1;
                if (!StringComparer.Ordinal.Equals(qualifiedName, storedArgument))
                    fullName = string.Concat(fullName.AsSpan(0, nameStart), storedArgument, fullName.AsSpan(nameStart + qualifiedName.Length));

                nextArgumentIndex = nameStart + storedArgument.Length + 1;
            }
        }

        if (Identity(type.Assembly).Namespace is { } storedNamespace)
        {
            var namespaceRoot = type.Assembly.GetName().Name!;
            if (fullName.StartsWith(namespaceRoot + ".", StringComparison.Ordinal))
                fullName = storedNamespace + fullName[namespaceRoot.Length..];
        }

        return fullName;
    }

    private static StoredIdentity Identity(Assembly assembly) => StoredIdentities.GetValue(assembly, static value =>
    {
        try
        {
            string? assemblyName = null;
            string? typeNamespace = null;
            foreach (var attribute in value.GetCustomAttributesData())
            {
                if (attribute.AttributeType.FullName != "System.Reflection.AssemblyMetadataAttribute")
                    continue;

                switch (attribute.ConstructorArguments[0].Value)
                {
                    case "Elsa.TypeAliasAssembly":
                        assemblyName = attribute.ConstructorArguments[1].Value as string;
                        break;
                    case "Elsa.TypeAliasNamespace":
                        typeNamespace = attribute.ConstructorArguments[1].Value as string;
                        break;
                }
            }

            return new StoredIdentity(assemblyName, typeNamespace);
        }
        catch (Exception exception) when (exception is FileNotFoundException or FileLoadException or TypeLoadException or BadImageFormatException)
        {
            // An assembly's optional attribute dependencies need not be present to name its types.
            return new StoredIdentity(null, null);
        }
    });

    private sealed record StoredIdentity(string? AssemblyName, string? Namespace);
}
