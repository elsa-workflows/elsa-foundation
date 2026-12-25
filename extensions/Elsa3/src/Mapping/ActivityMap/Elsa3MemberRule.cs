using System.Text.Json;

namespace Elsa3.Mapping.ActivityMap;

/// <summary>
/// The classification of one Elsa 3 member (input, output, port or serialized property) by a rule of the decision
/// record <c>specs/236-elsa3-activity-map/member-map.md</c>.
/// </summary>
/// <param name="Elsa3Name">The Elsa 3 member name, matched case-insensitively against the camelCase JSON property.</param>
/// <param name="Kind">What kind of member it is.</param>
/// <param name="Rule">How it converts.</param>
/// <param name="Elsa4Key">The exact Elsa 4 input or output key (ordinal), or the slot name for a child slot.</param>
/// <param name="Elsa3Default">The Elsa 3 effective default: emitted by <see cref="Elsa3MemberRuleKind.DefaultFlip"/>, compared by <see cref="Elsa3MemberRuleKind.RemovedInput"/>.</param>
/// <param name="Contract">The narrower Elsa 4 contract a <see cref="Elsa3MemberRuleKind.NarrowedContract"/> value must fit.</param>
/// <param name="Projection">The exact projection a lost output maps to, when one exists.</param>
/// <param name="BehaviourWarning">The <c>ELS3-BEHAVIOUR-*</c> code emitted when the member is bound (for a removed input: unless it equals the default).</param>
/// <param name="WhenBound">For a default flip: emit the default only when this other Elsa 3 member is bound.</param>
/// <param name="OnNull">
/// For an R1 or R5 input: what a JSON <c>null</c> converts to, from what Elsa 3 ran the member with (spec 267). Usually
/// unset on an R2 default flip or an R5 rule with an Elsa 3 default, whose default is emitted for a null as for an absent
/// member; set on a conditional R2 rule whose null converts otherwise (SendHttpRequest.ContentType).
/// </param>
public sealed record Elsa3MemberRule(
    string Elsa3Name,
    Elsa3MemberKind Kind,
    Elsa3MemberRuleKind Rule,
    string? Elsa4Key = null,
    JsonElement? Elsa3Default = null,
    Elsa3ValueContract? Contract = null,
    string? Projection = null,
    string? BehaviourWarning = null,
    string? WhenBound = null,
    Elsa3NullConversion? OnNull = null)
{
    /// <summary>Conversion of a missing input or a supported defaulted Elsa 3 input wrapper.</summary>
    public Elsa3NullConversion? OnAbsent { get; init; }

    /// <summary>Conversion of authored blank text that reaches this member's legacy conversion.</summary>
    public Elsa3NullConversion? OnBlank { get; init; }

    /// <summary>Conversion of a resolved Literal expression with a null or omitted value.</summary>
    public Elsa3NullConversion? OnLiteralNull { get; init; }

    /// <summary>
    /// For a lost output: the refusal message when it is captured, in place of the generic text. <c>{0}</c> is the
    /// captured property's name.
    /// </summary>
    public string? LostMessage { get; init; }

    /// <summary>For a lost output: the guidance when it is captured, in place of the generic text.</summary>
    public string? LostGuidance { get; init; }

    /// <summary>
    /// For a lost output whose Elsa 3 value never outlived a burst of execution (Send HTTP Request's <c>Result</c>): a
    /// capture that nothing reads has no effect, so it is dropped, and value-flow lowering refuses every read of the
    /// variable it was captured into (#6418).
    /// </summary>
    public bool DropWhenUnread { get; init; }

    /// <summary>
    /// For a carried output: Elsa 3's value wrapped the Elsa 4 output in more members (ExecuteWorkflow's
    /// <c>ExecuteWorkflowResult</c>), so value-flow lowering rewrites every read of the captured variable to the Elsa 4
    /// value it stood for (spec 1245 FR-010).
    /// </summary>
    public bool WrapsResult { get; init; }
}

/// <summary>What a JSON <c>null</c> member converts to (spec 267).</summary>
/// <param name="Rule">How it converts.</param>
/// <param name="Value">For <see cref="Elsa3NullRule.Emit"/>: the literal Elsa 3 ran the member with.</param>
/// <param name="Reason">For <see cref="Elsa3NullRule.Refuse"/>: what Elsa 3 did, which Elsa 4 cannot reproduce or represent.</param>
/// <param name="WhenBound">For <see cref="Elsa3NullRule.Refuse"/>: refuse only when this other Elsa 3 member is bound, else a typed null.</param>
public sealed record Elsa3NullConversion(Elsa3NullRule Rule, string? Value = null, string? Reason = null, string? WhenBound = null);

/// <summary>How a JSON <c>null</c> member converts.</summary>
public enum Elsa3NullRule
{
    /// <summary>Elsa 3 ran with a value Elsa 4's default equals: no binding.</summary>
    NoBinding,

    /// <summary>Elsa 3 ran with null, and the Elsa 4 input accepts null: a <c>Literal</c> holding null.</summary>
    TypedNull,

    /// <summary>Elsa 3 ran with a value Elsa 4's default differs from: that value, as a literal.</summary>
    Emit,

    /// <summary>Elsa 4 cannot reproduce or represent what Elsa 3 did: <c>ELS3-ACTIVITY-NULL-UNCONVERTIBLE</c>.</summary>
    Refuse
}

/// <summary>The kind of an Elsa 3 member.</summary>
public enum Elsa3MemberKind
{
    Input,
    Output,
    Port,
    Property,
    CustomProperty,

    /// <summary>An Elsa 4 member with no Elsa 3 source; the Elsa 3 effective behaviour is emitted as its value (R2).</summary>
    Synthetic
}

/// <summary>The member-map rule a member converts by (R1–R9).</summary>
public enum Elsa3MemberRuleKind
{
    /// <summary>R1: same member, or a rename.</summary>
    Carry,

    /// <summary>R1: an Elsa 3 port carried into an Elsa 4 child slot.</summary>
    ChildSlot,

    /// <summary>R2: Elsa 4's default differs; the Elsa 3 effective value is emitted when the node leaves it unset.</summary>
    DefaultFlip,

    /// <summary>R3: no Elsa 4 counterpart; removed only when absent or equal to the default.</summary>
    RemovedInput,

    /// <summary>R4: output with no Elsa 4 counterpart; removed when nothing captures it.</summary>
    LostOutput,

    /// <summary>R5: converted only when the value provably fits the narrower contract.</summary>
    NarrowedContract,

    /// <summary>R7: structure generated deterministically by a node rewrite.</summary>
    Structure,

    /// <summary>R8: graph-level data applied by graph conversion (#2705).</summary>
    GraphLevel,

    /// <summary>R9: display only; removed without a diagnostic.</summary>
    DisplayOnly,

    /// <summary>R6 for a use: the member must equal the default (absent counts only when the default is null), else the use has no Elsa 4 counterpart.</summary>
    UseRestriction,

    /// <summary>A captured output whose Elsa 4 counterpart has different semantics: unconvertible when captured, removed otherwise.</summary>
    SemanticsChanged
}

/// <summary>The narrower Elsa 4 contract an R5 value must fit.</summary>
public enum Elsa3ValueContract
{
    LiteralOnly,
    StringOnly,
    JsonOnly,
    EnumNameToInt,
    SecretReferenceOnly,
    LiteralTimeSpanToString,

    /// <summary>An HTTP method Elsa 4 sends; PATCH and OPTIONS have no counterpart (R6).</summary>
    HttpMethodSupported,

    /// <summary>
    /// The workflow a DispatchWorkflow or ExecuteWorkflow starts (spec 1255 FR-018): a literal id is carried and pinned
    /// at publication; an expression is carried too, and reported, because Elsa 4 then chooses the workflow when the
    /// step runs and checks nothing at publication.
    /// </summary>
    DispatchTarget,

    /// <summary>
    /// An HttpEndpoint's supported methods (#6310): a fixed list of method names, whether Elsa 3 declared it
    /// <c>String[]</c> or <c>List&lt;String&gt;</c> and held it as a literal or an Object expression. Elsa 4 fixes the
    /// methods when the workflow is published, so a computed list is refused.
    /// </summary>
    HttpEndpointMethods,

    /// <summary>
    /// A WriteHttpResponse body (spec 256): text (a literal, or a value declared <c>String</c>) fits; any other value fits
    /// when the response content type is unset or JSON, so Elsa 4 sends JSON as Elsa 3 did. A script with a typed
    /// declaration is then refused by value-flow lowering (spec 256 FR-013).
    /// </summary>
    HttpResponseBody,

    /// <summary>
    /// WriteHttpResponse and SendHttpRequest headers (#3202, spec 1250): Elsa 3 saves an empty header map, which is no
    /// Elsa 4 binding; a literal map is bound as an object with an array of values per header (a request header with one
    /// value keeps it as one string), which the Elsa 4 header dictionary reads; a JavaScript request-header map parses a
    /// string result as Elsa 3 did, a Liquid one is refused, and any other expression is carried.
    /// </summary>
    HttpHeaderMap,

    /// <summary>
    /// A RunJavaScript body (plan D-16): rewritten in script mode, its Elsa 3 reads bound through the activity's
    /// <c>arguments</c> input and its completion value returned.
    /// </summary>
    ScriptBody,

    /// <summary>A nonempty legacy HTTP status list; cleared lists have incompatible non-2xx routing.</summary>
    NonemptyHttpStatusCodes,

    /// <summary>A positive literal recurring interval, without changing generic custom-map time span conversion.</summary>
    PositiveLiteralTimeSpan,

    /// <summary>A literal HTTP response status whose raw positive value the target retains.</summary>
    PositiveHttpResponseStatus,

    /// <summary>Legacy request text whose body presence the target can retain.</summary>
    HttpRequestContent,

    /// <summary>
    /// A DispatchWorkflow/ExecuteWorkflow input map (#5808): JSON as <see cref="JsonOnly"/>. Elsa 3 passed any name and
    /// matched names case-insensitively; Elsa 4 accepts only the names the target declares, spelled as declared. A literal
    /// map to a target in the same import is checked and its keys spelled as declared; any other binding is warned.
    /// </summary>
    DispatchInputs,

    /// <summary>
    /// A sequential ForEach collection. A binding Elsa 3 read as a value (a literal, an Object expression, a bare value)
    /// converts to the JSON array of the items Elsa 3 iterated: JSON text as read, other text as its characters. A value
    /// Elsa 3 could not load or faulted on every run, one whose items depended on the Elsa 3 host's culture, and one whose
    /// items Elsa 4 cannot hold are refused (#6010). In a loop without a body, or with an empty Flowchart or Sequence as its
    /// body, no activity read an item, so it converts those last two to an empty list.
    /// </summary>
    ForEachCollection,

    /// <summary>
    /// A ParallelForEach collection. Elsa 3 read a value (a literal, an Object expression, a bare value) as text, which is
    /// no list, and ran no pass; that is refused, because no author can have meant it.
    /// </summary>
    ParallelForEachCollection
}
