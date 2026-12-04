using Acornima.Ast;
using Elsa.Expressions.JavaScript.Core.Contracts;

namespace Elsa.Expressions.JavaScript.Jint.Services;

/// <summary>
/// What a library's functions reach outside the library (spec 1252 FR-009, FR-009a): a workflow root it names, a name
/// it assigns to that nothing declares, and the <c>root.member</c> names it reads from a root it does not declare.
/// A name counts as declared for the whole function that declares it, nested functions included; a block-scoped
/// declaration is not narrowed to its block.
/// </summary>
internal static class JavaScriptLibraryScopes
{
    public sealed record Result(
        (string Name, int Line)? ForbiddenReference,
        (string Name, int Line)? UndeclaredWrite,
        IReadOnlyList<(string Name, int Line)> QualifiedReads);

    // The roots a script reads workflow state through, and the two ways to reach them without naming them.
    private static readonly HashSet<string> Forbidden = new(JavaScriptBuiltInFunctions.ReadRoots, StringComparer.Ordinal)
    {
        "workflowState", JavaScriptScriptBuiltIns.Complete, "getVariable", "globalThis", "eval",
    };

    public static Result Analyze(Script script, IEnumerable<string> functions)
    {
        var walker = new Walker();
        walker.Scopes.Push(new HashSet<string>(functions, StringComparer.Ordinal));
        foreach (var statement in script.Body)
            walker.Visit(statement, script);
        return new Result(walker.ForbiddenReference, walker.UndeclaredWrite, walker.QualifiedReads);
    }

    private sealed class Walker
    {
        public Stack<HashSet<string>> Scopes { get; } = new();
        public (string Name, int Line)? ForbiddenReference { get; private set; }
        public (string Name, int Line)? UndeclaredWrite { get; private set; }
        public List<(string Name, int Line)> QualifiedReads { get; } = [];

        public void Visit(Node node, Node? parent)
        {
            switch (node)
            {
                case IFunction function:
                    var scope = new HashSet<string>(StringComparer.Ordinal);
                    if (node is not ArrowFunctionExpression)
                        scope.Add("arguments");
                    Bind(function.Id, scope);
                    foreach (var parameter in function.Params)
                        Bind(parameter, scope);
                    Declare(function.Body, scope);
                    Scopes.Push(scope);
                    foreach (var child in node.ChildNodes)
                        Visit(child, node);
                    Scopes.Pop();
                    return;
                // new.target names nothing.
                case MetaProperty:
                    return;
                case Identifier identifier when IsReference(identifier, parent) && !IsDeclared(identifier.Name):
                    if (Forbidden.Contains(identifier.Name))
                        ForbiddenReference ??= (identifier.Name, Line(identifier));
                    return;
                case AssignmentExpression { Left: Identifier target } when !IsDeclared(target.Name):
                    UndeclaredWrite ??= (target.Name, Line(target));
                    break;
                case UpdateExpression { Argument: Identifier target } when !IsDeclared(target.Name):
                    UndeclaredWrite ??= (target.Name, Line(target));
                    break;
                case ForInStatement { Left: Identifier target } when !IsDeclared(target.Name):
                    UndeclaredWrite ??= (target.Name, Line(target));
                    break;
                case ForOfStatement { Left: Identifier target } when !IsDeclared(target.Name):
                    UndeclaredWrite ??= (target.Name, Line(target));
                    break;
                case MemberExpression { Computed: false, Object: Identifier root, Property: Identifier member } when !IsDeclared(root.Name):
                    QualifiedReads.Add(($"{root.Name}.{member.Name}", Line(node)));
                    break;
            }

            foreach (var child in node.ChildNodes)
                Visit(child, node);
        }

        private bool IsDeclared(string name) => Scopes.Any(scope => scope.Contains(name));

        // Everything a function body declares, without entering a nested function: its declarations are its own.
        private static void Declare(Node? node, HashSet<string> scope)
        {
            switch (node)
            {
                case null:
                    return;
                case FunctionDeclaration declaration:
                    Bind(declaration.Id, scope);
                    return;
                case IFunction:
                    return;
                case VariableDeclarator declarator:
                    Bind(declarator.Id, scope);
                    break;
                case ClassDeclaration { Id: { } id }:
                    Bind(id, scope);
                    break;
                case ClassExpression { Id: { } id }:
                    Bind(id, scope);
                    break;
                case CatchClause { Param: { } parameter }:
                    Bind(parameter, scope);
                    break;
            }

            foreach (var child in node.ChildNodes)
                Declare(child, scope);
        }

        // The names a binding pattern declares; a property key in a destructuring pattern declares nothing.
        private static void Bind(Node? pattern, HashSet<string> scope)
        {
            switch (pattern)
            {
                case Identifier identifier:
                    scope.Add(identifier.Name);
                    break;
                case ObjectPattern objectPattern:
                    foreach (var property in objectPattern.Properties)
                        Bind(property is Property { Value: var value } ? value : property, scope);
                    break;
                case ArrayPattern arrayPattern:
                    foreach (var element in arrayPattern.Elements)
                        Bind(element, scope);
                    break;
                case AssignmentPattern assignment:
                    Bind(assignment.Left, scope);
                    break;
                case RestElement rest:
                    Bind(rest.Argument, scope);
                    break;
            }
        }

        // An identifier that names a binding, not a member, a key or a label.
        private static bool IsReference(Identifier identifier, Node? parent) => parent switch
        {
            MemberExpression member when !member.Computed && ReferenceEquals(member.Property, identifier) => false,
            Property property when !property.Computed && !property.Shorthand && ReferenceEquals(property.Key, identifier) => false,
            MethodDefinition method when !method.Computed && ReferenceEquals(method.Key, identifier) => false,
            PropertyDefinition property when !property.Computed && ReferenceEquals(property.Key, identifier) => false,
            LabeledStatement label when ReferenceEquals(label.Label, identifier) => false,
            BreakStatement or ContinueStatement => false,
            _ => true
        };

        private static int Line(Node node) => node.Location.Start.Line;
    }
}
