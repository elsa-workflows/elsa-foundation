using Acornima.Ast;
using Elsa.Expressions.JavaScript.Core.Contracts;

namespace Elsa.Expressions.JavaScript.Jint.Services;

/// <summary>
/// What a library's functions reach outside the library (spec 1252 FR-009, FR-009a): a workflow root it names, a name
/// it assigns to that nothing declares, and the <c>root.member</c> names it reads from a root it does not declare.
/// A name is declared where strict mode declares it: a var for its whole function, a let, const, class, function or
/// catch parameter for its block. A use before the declaration in the same block counts as declared.
/// </summary>
internal static class JavaScriptLibraryScopes
{
    public sealed record Result(
        (string Name, int Line)? ForbiddenReference,
        (string Name, int Line)? UndeclaredWrite,
        IReadOnlyList<(string Name, int Line)> QualifiedReads);

    // The roots and functions a script reaches workflow state through, and the ways to reach them without naming them.
    private static readonly HashSet<string> Forbidden = new(JavaScriptBuiltInFunctions.ReadRoots, StringComparer.Ordinal)
    {
        "workflowState", JavaScriptScriptBuiltIns.Complete, "getVariable", "setVariable", "globalThis", "eval", "Function",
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
            // A function's scope holds its parameters, its var declarations and what its body declares at its top;
            // a block, a loop head, a switch and a catch clause hold the let, const, class and function declarations
            // made directly in them, as strict mode scopes them.
            var scope = node switch
            {
                IFunction function => FunctionScope(node, function),
                BlockStatement or StaticBlock or SwitchStatement or ForStatement or ForInStatement or ForOfStatement or CatchClause
                    or ClassExpression or ClassDeclaration => LexicalScope(node),
                _ => null
            };
            if (scope is not null)
                Scopes.Push(scope);

            switch (node)
            {
                // new.target names nothing.
                case MetaProperty:
                    break;
                case Identifier identifier:
                    if (IsReference(identifier, parent) && !IsDeclared(identifier.Name) && Forbidden.Contains(identifier.Name))
                        ForbiddenReference ??= (identifier.Name, Line(identifier));
                    break;
                default:
                    switch (node)
                    {
                        case AssignmentExpression assignment:
                            Write(assignment.Left);
                            break;
                        case UpdateExpression update:
                            Write(update.Argument);
                            break;
                        case ForInStatement { Left: not VariableDeclaration } forIn:
                            Write(forIn.Left);
                            break;
                        case ForOfStatement { Left: not VariableDeclaration } forOf:
                            Write(forOf.Left);
                            break;
                        case MemberExpression { Computed: false, Object: Identifier root, Property: Identifier member } when !IsDeclared(root.Name):
                            QualifiedReads.Add(($"{root.Name}.{member.Name}", Line(node)));
                            break;
                    }

                    foreach (var child in node.ChildNodes)
                        Visit(child, node);
                    break;
            }

            if (scope is not null)
                Scopes.Pop();
        }

        private bool IsDeclared(string name) => Scopes.Any(scope => scope.Contains(name));

        // The names an assignment target writes: an identifier, or the identifiers of a destructuring pattern.
        private void Write(Node target)
        {
            var names = new List<Identifier>();
            Targets(target, names);
            foreach (var name in names)
            {
                if (!IsDeclared(name.Name))
                    UndeclaredWrite ??= (name.Name, Line(name));
            }
        }

        private static void Targets(Node? pattern, List<Identifier> names)
        {
            switch (pattern)
            {
                case Identifier identifier:
                    names.Add(identifier);
                    break;
                case ObjectPattern objectPattern:
                    foreach (var property in objectPattern.Properties)
                        Targets(property is Property { Value: var value } ? value : property, names);
                    break;
                case ArrayPattern arrayPattern:
                    foreach (var element in arrayPattern.Elements)
                        Targets(element, names);
                    break;
                case AssignmentPattern assignment:
                    Targets(assignment.Left, names);
                    break;
                case RestElement rest:
                    Targets(rest.Argument, names);
                    break;
            }
        }

        private static HashSet<string> FunctionScope(Node node, IFunction function)
        {
            var scope = new HashSet<string>(StringComparer.Ordinal);
            if (node is not ArrowFunctionExpression)
                scope.Add("arguments");
            // A function expression's own name is visible inside it; a declaration's name belongs to the scope around it.
            if (node is not FunctionDeclaration)
                Bind(function.Id, scope);
            foreach (var parameter in function.Params)
                Bind(parameter, scope);
            Vars(function.Body, scope);
            if (function.Body is FunctionBody body)
                Lexical(body.Body, scope);
            return scope;
        }

        // What a block-like node declares directly: let, const, class and function declarations, a loop head's let or
        // const, a catch parameter, a class's own name.
        private static HashSet<string> LexicalScope(Node node)
        {
            var scope = new HashSet<string>(StringComparer.Ordinal);
            switch (node)
            {
                case StaticBlock block:
                    Lexical(block.Body, scope);
                    foreach (var statement in block.Body)
                        Vars(statement, scope);
                    break;
                case BlockStatement block:
                    Lexical(block.Body, scope);
                    break;
                case SwitchStatement @switch:
                    foreach (var @case in @switch.Cases)
                        Lexical(@case.Consequent, scope);
                    break;
                case ForStatement { Init: VariableDeclaration declaration }:
                    Lexical([declaration], scope);
                    break;
                case ForInStatement { Left: VariableDeclaration declaration }:
                    Lexical([declaration], scope);
                    break;
                case ForOfStatement { Left: VariableDeclaration declaration }:
                    Lexical([declaration], scope);
                    break;
                case CatchClause { Param: { } parameter }:
                    Bind(parameter, scope);
                    break;
                case ClassExpression { Id: { } id }:
                    Bind(id, scope);
                    break;
                case ClassDeclaration { Id: { } id }:
                    Bind(id, scope);
                    break;
            }

            return scope;
        }

        private static void Lexical(IEnumerable<Node> statements, HashSet<string> scope)
        {
            foreach (var statement in statements)
            {
                switch (statement)
                {
                    case VariableDeclaration { Kind: not VariableDeclarationKind.Var } declaration:
                        foreach (var declarator in declaration.Declarations)
                            Bind(declarator.Id, scope);
                        break;
                    case FunctionDeclaration { Id: { } id }:
                        Bind(id, scope);
                        break;
                    case ClassDeclaration { Id: { } id }:
                        Bind(id, scope);
                        break;
                }
            }
        }

        // Every var a function declares, at any depth, without entering a nested function: a var belongs to the
        // whole function.
        private static void Vars(Node? node, HashSet<string> scope)
        {
            switch (node)
            {
                case null:
                    return;
                // A function and a class static block hold their own vars.
                case IFunction or StaticBlock:
                    return;
                case VariableDeclaration { Kind: VariableDeclarationKind.Var } declaration:
                    foreach (var declarator in declaration.Declarations)
                        Bind(declarator.Id, scope);
                    break;
            }

            foreach (var child in node.ChildNodes)
                Vars(child, scope);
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
