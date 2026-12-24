using Acornima;
using Acornima.Ast;
using Elsa.Expressions.JavaScript.Core.Contracts;
using static Elsa3.Mapping.Services.Elsa3JavaScriptSyntax;

namespace Elsa3.Mapping.Services;

/// <summary>Where a script got a GUID that was a live .NET <c>Guid</c> in Elsa 3.</summary>
internal enum Elsa3GuidOrigin
{
    /// <summary>Elsa 3's own <c>newGuid()</c> or <c>parseGuid(text)</c>.</summary>
    Function,

    /// <summary><c>Guid.NewGuid()</c> or <c>Guid.Parse(text)</c>.</summary>
    Type
}

/// <summary>
/// Follows the GUIDs of an Elsa 3 script (#6411). A GUID was a live .NET <c>Guid</c> in Elsa 3 and is its 36-character text
/// in Elsa 4, so <c>g.toString('N')</c> converts only where <c>g</c> is known to hold one. A name holds one when the script
/// declares the name once and gives it nothing but GUIDs: a <c>var</c>, <c>let</c> or <c>const</c>, or a parameter of a
/// function that is called where it is written.
/// </summary>
internal sealed class Elsa3GuidFlow
{
    private readonly Dictionary<Node, Node> _parents = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> _declarations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Elsa3GuidOrigin> _names = new(StringComparer.Ordinal);

    // The values given to each name; null is a value that is not known here.
    private readonly Dictionary<string, List<Node?>> _writes = new(StringComparer.Ordinal);

    // What the script compares by identity or asks the type of, and may be a GUID that is not followed there.
    private readonly IReadOnlyList<Node> _compared;

    public Elsa3GuidFlow(Script script)
    {
        SetParents(script);
        foreach (var node in _parents.Keys)
            CollectWrites(node);

        bool changed;
        do
        {
            changed = false;
            foreach (var (name, writes) in _writes)
            {
                if (_names.ContainsKey(name) || _declarations.GetValueOrDefault(name) != 1)
                    continue;
                var origins = writes.Select(value => value is null ? null : OriginOf(value)).ToArray();
                if (origins.Any(origin => origin is null))
                    continue;
                _names[name] = origins.Max()!.Value;
                changed = true;
            }
        } while (changed);

        FormatsUnknownValue = _parents.Keys.OfType<CallExpression>().Any(call =>
            call.Callee is MemberExpression member && FixedKey(member) is "toString" or "ToString" &&
            call.Arguments is [not NumericLiteral, ..] && OriginOf(((MemberExpression)call.Callee).Object) is null);
        _compared = _parents.Keys.SelectMany(ComparedOperands).Where(operand => OriginOf(operand) is null && MayHoldGuid(operand, [])).ToArray();
    }

    /// <summary>The values that <paramref name="node"/> compares with something a GUID or its text may equal.</summary>
    private IEnumerable<Node> ComparedOperands(Node node) => node switch
    {
        BinaryExpression { Operator: Operator.StrictEquality or Operator.StrictInequality } comparison =>
            IsNeverGuidText(comparison.Left) || IsNeverGuidText(comparison.Right) ? [] : [comparison.Left, comparison.Right],
        NonUpdateUnaryExpression { Operator: Operator.TypeOf } type => [type.Argument],
        SwitchStatement choice => choice.Cases.All(option => option.Test is null || IsNeverGuidText(option.Test)) ? [] : [choice.Discriminant],
        _ => []
    };

    /// <summary>Whether <paramref name="value"/> is a constant that equals neither a GUID nor its text.</summary>
    private bool IsNeverGuidText(Node value) => value switch
    {
        StringLiteral text => !Guid.TryParse(text.Value, out _),
        Literal => true,
        Identifier { Name: "undefined" } => !IsDeclared("undefined"),
        _ => false
    };

    /// <summary>Whether <paramref name="value"/> may give a GUID that the script passed on, returned or stored itself.</summary>
    private bool MayHoldGuid(Node? value, HashSet<string> seen) => value switch
    {
        Literal or TemplateLiteral or BinaryExpression or UnaryExpression => false,
        CallExpression call => MayHoldGuid(call.Callee, seen),
        MemberExpression member => MayHoldGuid(member.Object, seen),
        Identifier name => IsDeclared(name.Name) && seen.Add(name.Name) &&
                           (!_writes.TryGetValue(name.Name, out var writes) || writes.Any(write => MayHoldGuid(write, seen))),
        _ => true
    };

    /// <summary>
    /// Whether the script formats a value that is not a followed GUID, as in <c>x.toString('N')</c>. A GUID that got there
    /// another way would give other text in Elsa 4. A number (<c>n.toString(16)</c>) is no GUID format.
    /// </summary>
    public bool FormatsUnknownValue { get; }

    /// <summary>Where the GUID that <paramref name="value"/> gives came from; null when it is not known to be one.</summary>
    public Elsa3GuidOrigin? OriginOf(Node value) => value switch
    {
        CallExpression { Callee: Identifier { Name: JavaScriptBuiltInFunctions.NewGuid }, Arguments.Count: 0 } when !IsDeclared(JavaScriptBuiltInFunctions.NewGuid) => Elsa3GuidOrigin.Function,
        CallExpression { Callee: Identifier { Name: JavaScriptBuiltInFunctions.ParseGuid }, Arguments.Count: 1 } when !IsDeclared(JavaScriptBuiltInFunctions.ParseGuid) => Elsa3GuidOrigin.Function,
        CallExpression call when IsNewGuid(call) || IsParse(call) => IsDeclared("Guid") ? null : Elsa3GuidOrigin.Type,
        Identifier identifier when _names.TryGetValue(identifier.Name, out var origin) && IsValueReference(identifier, Parent(identifier)) => origin,
        _ => null
    };

    /// <summary><c>Guid.NewGuid()</c>; Jint also resolved the camel-case spelling.</summary>
    public static bool IsNewGuid(CallExpression call) => IsGuidMember(call, "NewGuid", "newGuid") && call.Arguments.Count == 0;

    /// <summary><c>Guid.Parse(text)</c>; Jint also resolved the camel-case spelling.</summary>
    public static bool IsParse(CallExpression call) => IsGuidMember(call, "Parse", "parse") && call.Arguments is [not (SpreadElement or SequenceExpression)];

    /// <summary>
    /// Whether everything done with the GUID <paramref name="value"/> gives is known here, and gives the same with its text:
    /// it is formatted, turned into text, tested, or put in a name that is followed itself.
    /// </summary>
    public bool IsFollowed(Node value) => Parent(value) switch
    {
        MemberExpression member => IsFormatted(member, value),
        BinaryExpression { Operator: Operator.Addition } => true,
        BinaryExpression { Operator: Operator.Equality or Operator.Inequality } comparison => comparison.Left is Literal || comparison.Right is Literal,
        NonUpdateUnaryExpression { Operator: Operator.LogicalNot } => true,
        IfStatement => true,
        ConditionalExpression conditional => ReferenceEquals(conditional.Test, value),
        // A tagged template hands its values to the tag function as they are.
        TemplateLiteral template => Parent(template) is not TaggedTemplateExpression,
        AssignmentExpression { Operator: Operator.AdditionAssignment } assignment => ReferenceEquals(assignment.Right, value),
        AssignmentExpression { Operator: Operator.Assignment, Left: Identifier target } assignment =>
            ReferenceEquals(target, value) || _names.ContainsKey(target.Name) && Parent(assignment) is ExpressionStatement,
        VariableDeclarator { Id: Identifier target } => _names.ContainsKey(target.Name),
        CallExpression { Callee: IFunction function } call => call.Arguments.ToList().FindIndex(argument => ReferenceEquals(argument, value)) is >= 0 and var index &&
                                                              index < function.Params.Count && function.Params[index] is Identifier parameter && _names.ContainsKey(parameter.Name),
        IFunction function => function.Params.Any(parameter => ReferenceEquals(parameter, value)),
        // The result of the script, which leaves it as JSON text.
        ExpressionStatement or ReturnStatement => !Ancestors(value).Any(enclosing => enclosing is IFunction or ClassBody or StaticBlock),
        _ => false
    };

    /// <summary>
    /// Whether the GUID <paramref name="value"/> gives is used where its text behaves unlike the .NET object whatever
    /// follows: a member other than its formatting, an identity comparison or <c>typeof</c>. A GUID that the script passes
    /// to its own function, returns or stores counts when the script compares a value that may be that GUID.
    /// </summary>
    public bool IsUsedAsObject(Node value) => Parent(value) switch
    {
        MemberExpression member => ReferenceEquals(member.Object, value) && !IsFormatted(member, value),
        BinaryExpression { Operator: Operator.StrictEquality or Operator.StrictInequality } => true,
        NonUpdateUnaryExpression { Operator: Operator.TypeOf } => true,
        Property property => IsCompared(FixedKey(property)),
        AssignmentExpression { Left: MemberExpression target } => IsCompared(FixedKey(target)),
        CallExpression call => _compared.Count > 0 && MayHoldGuid(call.Callee, []),
        ArrayExpression or ReturnStatement or ArrowFunctionExpression => _compared.Count > 0,
        _ => false
    };

    /// <summary>Whether the script compares what it stored under <paramref name="key"/>; null is a key known only at run time.</summary>
    private bool IsCompared(string? key) => _compared.Any(operand => operand switch
    {
        MemberExpression member => key is null || FixedKey(member) is not { } read || read == key,
        Identifier name => key is null || name.Name == key,
        _ => true
    });

    private bool IsFormatted(MemberExpression member, Node value) =>
        ReferenceEquals(member.Object, value) && member is { Computed: false, Property: Identifier { Name: "toString" or "ToString" } } &&
        Parent(member) is CallExpression call && ReferenceEquals(call.Callee, member);

    private static bool IsGuidMember(CallExpression call, string name, string camelCaseName) =>
        call.Callee is MemberExpression { Computed: false, Object: Identifier { Name: "Guid" }, Property: Identifier member } &&
        (member.Name == name || member.Name == camelCaseName);

    private bool IsDeclared(string name) => _declarations.ContainsKey(name);

    private Node? Parent(Node node) => _parents.GetValueOrDefault(node);

    private IEnumerable<Node> Ancestors(Node node)
    {
        for (var parent = Parent(node); parent is not null; parent = Parent(parent))
            yield return parent;
    }

    private void SetParents(Node node)
    {
        foreach (var child in node.ChildNodes)
        {
            _parents[child] = node;
            SetParents(child);
        }
    }

    private void CollectWrites(Node node)
    {
        switch (node)
        {
            case VariableDeclarator declarator:
                Declare(declarator.Id);
                // The head of a for-in or for-of loop gives the name its values.
                if (declarator.Init is not null || declarator.Id is not Identifier || Parent(Parent(declarator)!) is ForInStatement or ForOfStatement)
                    Write(declarator.Id, declarator.Init);
                break;
            case IFunction function:
                Declare(function.Id);
                Write(function.Id, null);
                for (var index = 0; index < function.Params.Count; index++)
                {
                    Declare(function.Params[index]);
                    Write(function.Params[index], ArgumentOf(function, node, index));
                }
                break;
            case IClass @class:
                Declare(@class.Id);
                Write(@class.Id, null);
                break;
            case CatchClause caught:
                Declare(caught.Param);
                Write(caught.Param, null);
                break;
            case AssignmentExpression assignment:
                Write(assignment.Left, assignment.Operator == Operator.Assignment ? assignment.Right : null);
                break;
            case UpdateExpression update:
                Write(update.Argument, null);
                break;
            case ForInStatement { Left: not VariableDeclaration } loop:
                Write(loop.Left, null);
                break;
            case ForOfStatement { Left: not VariableDeclaration } loop:
                Write(loop.Left, null);
                break;
        }
    }

    /// <summary>What a function that is called where it is written, and nowhere else, gets for a parameter.</summary>
    private Node? ArgumentOf(IFunction function, Node node, int index) =>
        function.Id is null && Parent(node) is CallExpression call && ReferenceEquals(call.Callee, node) && index < call.Arguments.Count &&
        !call.Arguments.Any(argument => argument is SpreadElement) && !_parents.Keys.Any(used => used is Identifier { Name: "arguments" })
            ? call.Arguments[index]
            : null;

    private void Declare(Node? pattern)
    {
        foreach (var name in Names(pattern))
            _declarations[name] = _declarations.GetValueOrDefault(name) + 1;
    }

    private void Write(Node? target, Node? value)
    {
        foreach (var name in Names(target))
        {
            if (!_writes.TryGetValue(name, out var writes))
                _writes[name] = writes = [];
            writes.Add(target is Identifier ? value : null);
        }
    }

    private static HashSet<string> Names(Node? pattern)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        CollectBindings(pattern, names);
        return names;
    }
}
