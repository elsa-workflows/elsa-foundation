using Acornima;
using Acornima.Ast;

namespace Elsa3.Mapping.Services;

/// <summary>Questions about JavaScript syntax that need no conversion state.</summary>
internal static class Elsa3JavaScriptSyntax
{
    /// <summary>Whether <paramref name="identifier"/>, a child of <paramref name="parent"/>, reads or writes a name, and is not a member name, key or label.</summary>
    public static bool IsValueReference(Identifier identifier, Node? parent) => parent switch
    {
        MemberExpression { Computed: false } member when ReferenceEquals(member.Property, identifier) => false,
        Property { Computed: false } property when ReferenceEquals(property.Key, identifier) && !ReferenceEquals(property.Value, identifier) => false,
        MethodDefinition { Computed: false } method when ReferenceEquals(method.Key, identifier) => false,
        PropertyDefinition { Computed: false } field when ReferenceEquals(field.Key, identifier) => false,
        AccessorProperty { Computed: false } accessor when ReferenceEquals(accessor.Key, identifier) => false,
        LabeledStatement labeled when ReferenceEquals(labeled.Label, identifier) => false,
        BreakStatement or ContinueStatement => false,
        _ => true
    };

    /// <summary>The member name <paramref name="member"/> reads when the script's text fixes it; null when it is known only at run time.</summary>
    public static string? FixedKey(MemberExpression member) => FixedKey(member.Property, member.Computed);

    /// <summary>The key of <paramref name="property"/> when the script's text fixes it; null when it is known only at run time.</summary>
    public static string? FixedKey(Property property) => FixedKey(property.Key, property.Computed);

    /// <summary>The names of the members a script defines on its own objects and classes. A class's constructor is not one.</summary>
    public static HashSet<string> DefinedMembers(Node root)
    {
        var members = new HashSet<string>(StringComparer.Ordinal);
        Collect(root);
        return members;

        void Collect(Node node)
        {
            var name = node switch
            {
                MethodDefinition { Kind: not PropertyKind.Constructor } method => FixedKey(method.Key, method.Computed),
                PropertyDefinition field => FixedKey(field.Key, field.Computed),
                AssignmentExpression { Left: MemberExpression assigned } when FixedKey(assigned) != "constructor" => FixedKey(assigned),
                _ => null
            };
            if (name is not null)
                members.Add(name);
            if (node is ObjectExpression literal)
                members.UnionWith(literal.Properties.OfType<Property>().Select(FixedKey).OfType<string>());
            foreach (var child in node.ChildNodes)
                Collect(child);
        }
    }

    private static string? FixedKey(Node key, bool computed) => key is Identifier name && !computed ? name.Name : FixedText(key);

    private static string? FixedText(Node node) => node switch
    {
        Literal { Value: string text } => text,
        TemplateLiteral { Expressions.Count: 0 } template => template.Quasis[0].Value.Cooked,
        BinaryExpression { Operator: Operator.Addition } sum when FixedText(sum.Left) is { } left && FixedText(sum.Right) is { } right => left + right,
        _ => null
    };

    /// <summary>Adds the names a binding or assignment pattern binds to <paramref name="names"/>.</summary>
    public static void CollectBindings(Node? pattern, HashSet<string> names)
    {
        switch (pattern)
        {
            case Identifier identifier:
                names.Add(identifier.Name);
                break;
            case ArrayPattern array:
                foreach (var element in array.Elements)
                    CollectBindings(element, names);
                break;
            case ObjectPattern objectPattern:
                foreach (var property in objectPattern.Properties)
                    CollectBindings(property is Property { } bound ? bound.Value : property, names);
                break;
            case AssignmentPattern assigned:
                CollectBindings(assigned.Left, names);
                break;
            case RestElement rest:
                CollectBindings(rest.Argument, names);
                break;
        }
    }
}
