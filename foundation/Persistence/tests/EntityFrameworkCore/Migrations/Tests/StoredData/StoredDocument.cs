using System.Reflection;
using System.Text.Json;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.Tests.StoredData;

/// <summary>A document that Elsa stores: the type it is written from and, where one column holds several, what tells it apart.</summary>
internal sealed record StoredDocument(Type Type, string? Label = null)
{
    private static readonly Lazy<Type[]> ElsaTypes = new(() => Directory
        .EnumerateFiles(AppContext.BaseDirectory, "Elsa*.dll")
        .Select(path => AssemblyName.GetAssemblyName(path))
        .Where(name => name.Name != typeof(StoredDocument).Assembly.GetName().Name)
        .SelectMany(name => LoadableTypes(Assembly.Load(name)))
        .ToArray());

    public static implicit operator StoredDocument(Type type) => new(type);
    public static implicit operator StoredDocument(string type) => new(TypeNamed(type));
    public static implicit operator StoredDocument((string Label, Type Type) document) => new(document.Type, document.Label);
    public static implicit operator StoredDocument((string Label, string Type) document) => new(TypeNamed(document.Type), document.Label);

    /// <summary>
    /// Finds a type that this project can't name because it is private or internal, by its name: <c>Type</c>,
    /// <c>Outer+Inner</c> or, where that is not enough, <c>Namespace.Type</c>. With <c>[]</c> behind it, it is an array.
    /// </summary>
    public static Type TypeNamed(string name)
    {
        if (name.EndsWith("[]", StringComparison.Ordinal))
            return TypeNamed(name[..^2]).MakeArrayType();

        var found = ElsaTypes.Value.Where(type => NameOf(type) == name || type.FullName == name).ToArray();
        return found.Length == 1
            ? found[0]
            : throw new InvalidOperationException(
                $"{(found.Length == 0 ? "No type" : "More than one type")} is named '{name}'. If the type was renamed or moved, name it here as it " +
                "is called now. What is stored must stay the same, so the recorded contract should not change with it.");
    }

    public static IEnumerable<T> InstancesOf<T>() => ElsaTypes.Value
        .Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(T)))
        .Select(type => (T)Activator.CreateInstance(type)!);

    /// <summary>What a store has in a static member, such as the options it serializes with or a prefix it writes: <c>Store.Member</c>.</summary>
    public static T StaticMember<T>(string member)
    {
        var (owner, name) = (TypeNamed(member[..member.LastIndexOf('.')]), member[(member.LastIndexOf('.') + 1)..]);
        if (owner.IsGenericTypeDefinition)
            owner = owner.MakeGenericType([.. owner.GetGenericArguments().Select(parameter => parameter.GetGenericParameterConstraints()[0])]);

        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        return (T?)(owner.GetField(name, flags)?.GetValue(null) ?? owner.GetProperty(name, flags)?.GetValue(null))
               ?? throw new InvalidOperationException($"There is no static member '{member}'. If it was renamed or moved, name it here as it is called now.");
    }

    /// <summary>All types but those that need an assembly the tests don't carry, such as the package manager of a host.</summary>
    private static IEnumerable<Type> LoadableTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException exception) { return exception.Types.OfType<Type>(); }
    }

    private static string NameOf(Type type)
    {
        var name = type.Name.Split('`')[0];
        return type.DeclaringType is { } outer ? $"{NameOf(outer)}+{name}" : name;
    }
}
