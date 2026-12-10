using Elsa.Expressions.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Services;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.Options;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Design.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.ActivityMap;
using Elsa3.Mapping.ActivityMap.Rewrites;
using Elsa3.Mapping.Resolution;
using Elsa3.Mapping.Services;
using Elsa3.Models;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.Conversion;

/// <summary>
/// Normalizes a private clone of an Elsa 3 definition node by node: resolves each node, applies the member rules of
/// its map entry (R1–R9, W), runs the entry's rewrite strategy, pins intrinsic contracts, checks required inputs and
/// routes port children into slots. Properties are renamed to their exact Elsa 4 keys, so value-flow lowering and
/// mapping see Elsa 4 member names (research R-8). Every cause is a diagnostic; nothing throws for input.
/// </summary>
internal sealed partial class Elsa3ActivityNormalizer(
    Elsa3ActivityResolver resolver,
    IEnumerable<IElsa3NodeRewrite> rewrites,
    IWellKnownTypeRegistry wellKnownTypeRegistry,
    IObjectConverter objectConverter,
    IOptions<Elsa3ConversionOptions> conversionOptions,
    IOptions<Elsa3MappingOptions>? options = null,
    IVariableTypeDescriptorCatalog? typeDescriptors = null)
{
    /// <summary>
    /// The deepest JSON level an activity node may sit at. The state is limited to 64 JSON levels (System.Text.Json's
    /// default); a node's own arguments need up to six more levels. The root node sits at level 2, and each container
    /// adds the levels its native payload needs (<see cref="ContainerLevels"/>).
    /// </summary>
    internal const int MaxNodeJsonLevel = 58;

    private const int RootJsonLevel = 2;

    /// <summary>The deepest an activity may sit below the root in nested Sequence containers (4 levels each): 14.</summary>
    internal const int MaxSequenceNestingDepth = (MaxNodeJsonLevel - RootJsonLevel) / 4;
    private const string ParallelTypeKey = "Elsa.Activities.Parallel.Activities.Parallel";

    private static readonly JsonSerializerOptions Elsa3JsonOptions = new(Elsa.Serialization.Core.JsonBaseline.Options);
    private static readonly JsonElement JsonNull = JsonSerializer.SerializeToElement<object?>(null, options: Elsa.Serialization.Core.JsonBaseline.Options);
    private readonly IReadOnlyDictionary<Elsa3NodeRewriteKind, IElsa3NodeRewrite> _rewrites =
        rewrites.ToDictionary(rewrite => rewrite.Kind);

    public async ValueTask<Elsa3ConversionPlan> NormalizeAsync(
        Elsa3ConversionRequest request,
        Elsa3WorkflowDefinition clone,
        CancellationToken cancellationToken)
    {
        var applyPolicies = options?.Value.ApplyElsa3NullPolicies ?? true;
        var plan = new Elsa3ConversionPlan(request, clone) { ValuePolicies = new WorkflowValuePolicies(applyPolicies, applyPolicies) };
        plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(plan, Elsa3MigrationDiagnosticSeverity.Info,
            Elsa3ActivityDiagnosticCodes.NullPolicies, applyPolicies
                ? "The converted workflow records DefaultOnNull and UndefinedAsNull."
                : "The converted workflow keeps native Elsa 4 null and undefined rules.",
            applyPolicies ? "These policies remain pinned when the workflow is exported and imported without the converter."
                : "Explicit null for a non-nullable target and consumed undefined values are refused.", "$.strategyOptions.nullHandling"));
        MapWorkflowOptions(plan);
        if (clone.Root is null)
            return plan;

        CheckWorkflowVariables(plan);
        CheckWorkflowInputs(plan);
        CheckArgumentStorageDrivers(plan, plan.Definition.Inputs, "Input", "inputs");
        CheckArgumentStorageDrivers(plan, plan.Definition.Outputs, "Output", "outputs");

        var pending = new Dictionary<Elsa3Activity, string>(ReferenceEqualityComparer.Instance);
        await VisitAsync(plan, clone.Root, "$.root", null, RootJsonLevel, pending, cancellationToken);

        // Graph conversion needs every child's Elsa 4 outcomes, so it runs once the tree is normalized, innermost
        // flowchart first (spec 239 R-1). Plans are added in visiting order, so reversing it puts children first.
        foreach (var flowchart in plan.Nodes.Values.Reverse().Where(Elsa3FlowchartGraphBuilder.IsFlowchart).ToArray())
            Elsa3FlowchartGraphBuilder.Build(plan, flowchart);
        return plan;
    }

    /// <summary>
    /// The guidance of <see cref="Elsa3ActivityDiagnosticCodes.InputDefaultRequired"/>. It names no default to declare: an Elsa 3.6.3 input has no default and no required flag, and held null
    /// when it was not supplied (<c>WorkflowDefinitionActivity.CopyInputOutputToVariablesAsync</c> sets the input's variable
    /// to the evaluated input or to null). Elsa 4 refuses an optional member of such a type without a declared default
    /// (ADR 0045, ADR 0089 decision 8), so no conversion keeps the null and the type (#6466).
    /// </summary>
    internal const string InputDefaultRequiredGuidance =
        "Elsa 3 held null when this input was not supplied. Elsa 4 needs a declared default for an optional input of this type, " +
        "and an Elsa 3 input cannot declare one. To keep null, type the input Object in Elsa 3 before converting: it converts " +
        "as Any, which accepts null. A script that reads it then gets the value as its caller passed it, not converted to this " +
        "type, so review the scripts that read the input. " +
        "A DateTime input shows the difference. In a workflow that is used as an activity, Elsa 3 converted what the caller passed to a date and time: a script got a date " +
        "('getAcmeDue().getFullYear()' works), and a script that put it in a request body with JSON.stringify wrote it in the form '2026-01-05T10:00:00.000Z'. " +
        "Typed Object, a caller that passes a text gives the script that text: it has no date members, and it reaches a request body exactly as the caller wrote it ('2026-01-05 10:00', for example). " +
        "Where a script needs the date, make it there, in Elsa 3, and keep null as null: 'getAcmeDue() == null ? null : new Date(getAcmeDue())' ('new Date(null)' is 1 January 1970, not null). " +
        "The same holds when a script returns the input inside an object that an activity then writes as JSON (the Content of a Send HTTP Request): typed DateTime, the activity wrote the date in ISO 8601 form, such as '2026-01-05T10:00:00Z'; " +
        "typed Object, it writes the caller's text as it is, so make the date in that script as well when the receiver needs the ISO form. A caller that passes a date and time value still gives one. " +
        "In a workflow that is started with inputs, and not used as an activity, Elsa 3 never converted an input for a script, so nothing changes for its scripts.";

    /// <summary>
    /// A workflow variable's starting value converts by Elsa 3's rule or is refused here, before mapping, so a converted
    /// definition never carries a starting value that fails at publish (spec 264 D-4).
    /// </summary>
    private void CheckWorkflowInputs(Elsa3ConversionPlan plan)
    {
        // Elsa 3.6.3 InputDefinition/ArgumentDefinition have neither requiredness nor a default; every input is optional.
        var index = 0;
        foreach (var input in plan.Definition.Inputs ?? [])
        {
            var type = ResolveType(input.Type);
            if (type.CollectionKind == CollectionKind.Single && !NullPolicyDefaults.AcceptsNull(type, wellKnownTypeRegistry, typeDescriptors) &&
                wellKnownTypeRegistry.TryGetTypeOrDefault(type.Alias, out var clrType) && !NullPolicyDefaults.TryGetTypeDefault(clrType, out _))
                plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(plan, Elsa3MigrationDiagnosticSeverity.Error,
                    Elsa3ActivityDiagnosticCodes.InputDefaultRequired, $"Input '{input.Name}' of type '{type.Alias}' has no default. Elsa 3 let a caller leave any input out, and then held null. Elsa 4 accepts an input of this type that may be left out only when it has a default.",
                    InputDefaultRequiredGuidance, $"$.inputs[{index}]"));
            index++;
        }
    }

    private void CheckIntrinsicNull(Elsa3RewriteContext context)
    {
        if (context.Node.Intrinsic is not { Kind: AuthoredWorkflowIntrinsicKind.Set or AuthoredWorkflowIntrinsicKind.SetOutput, ValueType: { } type } ||
            !context.Activity.AdditionalProperties.TryGetValue(Elsa3IntrinsicContracts.ValueKey, out var value) || !Elsa3TypedValues.IsNullLiteral(value))
            return;
        var supportedDefault = type.CollectionKind == CollectionKind.Single && wellKnownTypeRegistry.TryGetTypeOrDefault(type.Alias, out var clrType) &&
            NullPolicyDefaults.TryGetTypeDefault(clrType, out _);
        if (!NullPolicyDefaults.AcceptsNull(type, wellKnownTypeRegistry, typeDescriptors) && !(context.Plan.ValuePolicies.DefaultOnNull && supportedDefault))
            context.Error(NullUnconvertible, $"This activity sets a value of type '{type.Alias}' to null, and in Elsa 4 that type cannot hold null.",
                "In Elsa 3, set a value of that type instead of null, or change the type of the variable or output that is set to one that can hold null (Object, for example), and run the migration again. For a Boolean, a number or an enum there is a second way: run the migration with the converter's null policies on (the Elsa 3 null rules), so that Elsa 4 takes the type's default (false, 0 or the first enum value) where the workflow sets null.", Elsa3IntrinsicContracts.ValueKey);
        else
            context.Activity.AdditionalProperties[Elsa3IntrinsicContracts.ValueKey] = Elsa3TypedValues.CreateNull(type.Alias);
    }

    /// <summary>
    /// A workflow input or output on Elsa 3's Memory driver or a custom one converts to Elsa 4's default storage with a
    /// behaviour warning (<see cref="Elsa3StorageDriverCorrections"/>), reusable workflow or not.
    /// </summary>
    private static void CheckArgumentStorageDrivers(Elsa3ConversionPlan plan, IList<Elsa3WorkflowArgumentDefinition>? arguments, string kind, string member)
    {
        for (var index = 0; index < (arguments?.Count ?? 0); index++)
            if (Elsa3StorageDriverCorrections.Describe(kind, arguments![index].Name, arguments[index].StorageDriverType) is { } correction)
                plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(plan, Elsa3MigrationDiagnosticSeverity.Warning,
                    correction.Code, correction.Message, correction.Guidance, $"$.{member}[{index}]", correction.Metadata));
    }

    private void CheckWorkflowVariables(Elsa3ConversionPlan plan)
    {
        var variables = plan.Definition.Variables;
        for (var index = 0; index < variables.Count; index++)
        {
            var path = $"$.variables[{index}].value";
            var variableMetadata = new Dictionary<string, string> { ["VariableName"] = variables[index].Name };
            if (Elsa3VariableMapper.DescribeUnregisteredType(wellKnownTypeRegistry, variables[index]) is { } notice)
            {
                var noticeMetadata = new Dictionary<string, string>(notice.Metadata ?? new Dictionary<string, string>(), StringComparer.Ordinal)
                {
                    ["VariableName"] = variables[index].Name
                };
                plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(
                    plan,
                    Elsa3MigrationDiagnosticSeverity.Info,
                    Elsa3ImportDiagnosticCodes.VariableTypeUnregistered,
                    notice.Message,
                    notice.Guidance,
                    $"$.variables[{index}]",
                    noticeMetadata));
            }
            if (Elsa3StorageDriverCorrections.Describe("Variable", variables[index].Name, variables[index].StorageDriverTypeName) is { } correction)
                plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(plan, Elsa3MigrationDiagnosticSeverity.Warning,
                    correction.Code, correction.Message, correction.Guidance, $"$.variables[{index}]", correction.Metadata));
            if (TryMapVariable(plan, variables[index], path, out var mapped, out var refusal))
            {
                plan.WorkflowVariables.Add(variables[index], mapped);
                plan.WorkflowVariableTypes[variables[index]] = mapped.Type;
                continue;
            }
            plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(
                plan,
                Elsa3MigrationDiagnosticSeverity.Error,
                refusal!.Code,
                refusal.Message,
                refusal.Guidance,
                $"$.variables[{index}]",
                variableMetadata));
        }
    }

    private bool TryMapVariable(Elsa3ConversionPlan plan, Elsa3Variable source, string path,
        out Elsa.Expressions.Core.Models.VariableDefinition mapped, out Elsa3VariableRefusal? refusal)
    {
        var notes = new List<Elsa3LiteralConversion.Note>();
        var success = Elsa3VariableMapper.TryMap(wellKnownTypeRegistry, objectConverter, source, out mapped, out refusal,
            typeDescriptors: typeDescriptors, options: conversionOptions.Value, report: notes.Add);
        foreach (var note in notes)
            plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(plan, note.Severity, note.Code, note.Message, note.Guidance,
                path + note.Path[1..], new Dictionary<string, string> { ["VariableName"] = source.Name }));
        if (notes.Any(note => note.Code == LiteralDateInterpreted) && plan.Diagnostics.All(note => note.Code != Elsa3ImportDiagnosticCodes.DateInterpretationApplied))
            plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(plan, Elsa3MigrationDiagnosticSeverity.Info,
                Elsa3ImportDiagnosticCodes.DateInterpretationApplied,
                conversionOptions.Value.SourceTimeZone is null
                    ? $"The workflow's starting values were converted with {conversionOptions.Value.DateInterpretation}."
                    : $"The workflow's starting values were converted with {conversionOptions.Value.DateInterpretation}, in the configured source time zone.",
                "Keep the same date interpretation when converting this workflow again.", path));
        return success;
    }

    /// <summary>
    /// A FlowFork, FlowJoin or Start: graph conversion consumes it, so its setting (fork branches, join mode) is kept
    /// before structure members are removed. Outside a flowchart Elsa 3 gives it no behaviour, so it is refused.
    /// </summary>
    private static void ReadGraphConstruct(Elsa3RewriteContext context)
    {
        if (context.Node.Resolved?.Entry?.Target is not Elsa3ActivityTarget.GraphConstruct construct)
            return;

        context.Node.GraphConstruct = construct.Kind;
        var setting = construct.Kind switch
        {
            Elsa3GraphConstructKind.Fork => "Branches",
            Elsa3GraphConstructKind.Join => "Mode",
            _ => null
        };
        if (setting is not null && context.TryGetProperty(setting, out _, out var value))
            context.Node.GraphConstructSetting = value.Clone();

        if (context.Node.Parent is not { } parent || !Elsa3FlowchartGraphBuilder.IsFlowchart(context.Plan.Find(parent)))
            context.Error(UnsupportedMode,
                $"Elsa 3 activity '{context.Activity.Type}' is not directly inside a Flowchart. It only does something there, where it becomes connections or the start node of the Elsa 4 flowchart; anywhere else Elsa 3 gave it no behaviour.",
                "In Elsa 3, remove the activity, or move it into a Flowchart, and run the migration again.");
    }

    /// <summary>Connections belong to a flowchart; anywhere else Elsa 3 never follows them (FR-012).</summary>
    private static void CheckConnectionsOwner(Elsa3RewriteContext context)
    {
        if (context.Activity.Connections is not { Count: > 0 } || Elsa3FlowchartGraphBuilder.IsFlowchart(context.Node))
            return;

        context.Error(GraphConnectionInvalid,
            $"Elsa 3 activity '{context.Activity.Type}' has connections, but only a Flowchart routes connections.",
            "Remove the connections, or make the container a Flowchart, before converting.",
            "connections");
    }

    private async ValueTask VisitAsync(
        Elsa3ConversionPlan plan,
        Elsa3Activity node,
        string jsonPath,
        Elsa3Activity? parent,
        int level,
        Dictionary<Elsa3Activity, string> childPaths,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // A node a rewrite synthesized (for example an HttpEndpoint projection) arrives with its plan already made.
        if (plan.Nodes.ContainsKey(node))
            return;

        var nodePlan = new Elsa3NodePlan(node, jsonPath, parent);
        plan.Nodes[node] = nodePlan;
        node.AdditionalProperties ??= new Dictionary<string, JsonElement>();
        // #6320: a typed literal with no value is a literal holding null, as Elsa 3 read it. Its own input slot is
        // dropped with it, so the slot is not taken for a reference to a variable or to another activity's result.
        // One with an escaped half of a character outside the Basic Multilingual Plane stays as written: Elsa 3 could not
        // load it, and the ForEach.Items check refuses it as written (on other activities, see #6679).
        foreach (var (name, value) in node.AdditionalProperties.ToArray())
            if (Elsa3TypedValues.IsUnsetLiteral(value, node) && !HoldsEscapedHalfCharacter(value))
                node.AdditionalProperties[name] = Elsa3TypedValues.AsUnset(value);

        if (level > MaxNodeJsonLevel)
        {
            Error(plan, nodePlan, NestingTooDeep,
                $"Elsa 3 activity '{Elsa3ConversionDiagnostics.NodeId(node)}' is nested too deep inside other activities: it would sit at JSON level {level} of the converted workflow, and the most is {MaxNodeJsonLevel}. " +
                "Each Sequence or Flowchart around it adds 4 levels, each If or loop 3, each Parallel or Switch 5 " +
                $"(at most {MaxSequenceNestingDepth} nested Sequences, 18 Ifs or loops, 11 Parallels or Switches).",
                "In Elsa 3, make the nesting less deep: move an inner part of the nested activities into a workflow of its own and start that workflow from here, and run the migration again.");
            return;
        }

        var resolution = await resolver.ResolveAsync(node, plan.Request.Replacements, cancellationToken);
        if (resolution.Failure is { } failure)
        {
            // An unresolved node has no structure to route children into, so the definition stays refused. The scan goes
            // on (#6231): its listed children and the activities its properties embed are visited for their own findings.
            Error(plan, nodePlan, failure.Code, failure.Message, failure.Guidance, failure.Metadata);
            LiftEmbeddedChildren(plan, nodePlan, childPaths);
            // Without a contract the node's variables are read as Elsa 3 container variables, so its children's reads
            // of them resolve and the variables' own findings are reported.
            ReadContainerVariables(
                new Elsa3RewriteContext(plan, nodePlan, resolver, ResolveType, (json, path) => ReadChild(plan, nodePlan, json, path, childPaths)),
                unresolved: true);
        }
        else
        {
            nodePlan.Resolved = resolution.Activity;
            var context = new Elsa3RewriteContext(plan, nodePlan, resolver, ResolveType, (json, path) => ReadChild(plan, nodePlan, json, path, childPaths));
            ApplyMembers(context);
            ReadGraphConstruct(context);
            CheckConnectionsOwner(context);
            ReadContainerVariables(context);
            if (nodePlan.Resolved!.Entry?.Rewrite is { } kind && _rewrites.TryGetValue(kind, out var rewrite))
                await rewrite.ApplyAsync(context, cancellationToken);
            RemoveConsumedStructure(context);
            PinIntrinsic(context);
            CheckIntrinsicNull(context);
            CheckRequiredInputs(context);
            if (nodePlan.Resolved?.Structure is null && nodePlan.Slots.Any(slot => slot.Child is not null))
                context.Error(UnknownMember,
                    $"Elsa 3 activity '{node.Type}' holds child activities, but the Elsa 4 activity it converts to, '{nodePlan.Resolved?.ActivityTypeKey ?? nodePlan.Resolved?.ActivityVersionId}', cannot hold activities, so they have no place to go.",
                    "In Elsa 3, move the child activities out of this activity (after it, for example) and run the migration again. When the Elsa 4 activity should be able to hold activities, install the Elsa 4 module that provides it that way.",
                    "activities");
        }

        var children = node.Activities ?? [];
        var childLevel = level + ContainerLevels(nodePlan);
        // A path names the child's place in the Elsa 3 source. A rewrite may have put a node of its own among the
        // children (an HttpEndpoint projection, right after the endpoint); it has no place in the source and must not
        // shift the paths of the children after it.
        var sourceIndex = 0;
        for (var index = 0; index < children.Count; index++)
        {
            var child = children[index];
            if (plan.Nodes.TryGetValue(child, out var made) && made.SynthesizedFrom is not null)
                continue;
            var childPath = childPaths.GetValueOrDefault(child) ?? $"{jsonPath}.activities[{sourceIndex}]";
            sourceIndex++;
            await VisitAsync(plan, child, childPath, node, childLevel, childPaths, cancellationToken);
        }
    }

    /// <summary>The JSON levels a container's native payload puts between it and its children.</summary>
    private static int ContainerLevels(Elsa3NodePlan node)
    {
        var slots = node.Resolved?.Structure?.Payload.Slots;
        if (slots is null || slots.Count == 0)
            return 4; // the generic activities-list shape, as Sequence and Flowchart store it
        return slots.Max(slot =>
            slot.CollectionProperty is not null ? 5 // structure > payload > items > [i] > child
            : string.Equals(slot.Cardinality, "Many", StringComparison.OrdinalIgnoreCase) ? 4 // structure > payload > list > [i]
            : 3); // structure > payload > child
    }

    private void ApplyMembers(Elsa3RewriteContext context)
    {
        var node = context.Node;
        var resolved = node.Resolved!;
        var entry = resolved.Entry;
        // An Elsa 3.0 export carries 'applicationProperties' (the earlier name of customProperties). Elsa 3 no longer
        // reads the member, so nothing in it has an effect there and it is left out here.
        var properties = context.Activity.AdditionalProperties
            .Where(property => !StringComparer.OrdinalIgnoreCase.Equals(property.Key, "applicationProperties"))
            // A content type given by a script that only returns one string is that string: the rules below decide on
            // a literal content type, and nothing a run could change is lost.
            .Select(property => StringComparer.OrdinalIgnoreCase.Equals(property.Key, "ContentType") && ConstantScriptText(property.Value) is { } constant
                ? KeyValuePair.Create(property.Key, Elsa3TypedValues.CreateLiteral("String", constant))
                : property)
            .ToArray();
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var boundBy = new Dictionary<string, string>(StringComparer.Ordinal);
        var correctedBy = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (propertyName, source) in properties)
        {
            // Spec 267 (research R-5): a literal holding null converts as a JSON null does.
            var value = Elsa3TypedValues.IsNullLiteral(source) ? JsonNull : source;
            if (entry is null)
            {
                BindByName(context, propertyName, value, result, boundBy);
                continue;
            }

            var rule = entry.FindMember(propertyName);
            if (rule is null || rule.Kind is Elsa3MemberKind.CustomProperty or Elsa3MemberKind.Synthetic)
            {
                context.Error(UnknownMember,
                    $"Elsa 3 activity '{context.Activity.Type}' has a property '{propertyName}' that the conversion does not know, so it cannot tell what the property did in Elsa 3.",
                    "When the property has no use, remove it from the activity in the Elsa 3 definition's JSON and run the migration again. When the activity needs it, report this finding, so that the conversion can be taught what the property does.",
                    propertyName);
                continue;
            }

            if (HasSourceCorrections(rule))
            {
                if (correctedBy.TryGetValue(rule.Elsa4Key!, out var other))
                {
                    context.Error(DuplicateInputBinding, $"Properties '{other}' and '{propertyName}' both set the same Elsa 4 member (an input or an output), '{rule.Elsa4Key}', so the conversion cannot tell which value to use.",
                        "In the Elsa 3 definition's JSON, keep one of the two properties on this activity and remove the other, and run the migration again.", propertyName);
                    continue;
                }
                correctedBy[rule.Elsa4Key!] = propertyName;
                if (ApplySourceCorrection(context, rule, propertyName, source, result, boundBy))
                    continue;
                value = WithoutSerializedInputMemoryReference(value);
            }
            ApplyRule(context, rule, propertyName, value, result, boundBy);
        }

        if (entry is not null)
        {
            foreach (var rule in entry.Members.Where(rule => rule.OnAbsent is not null &&
                         !properties.Any(property => StringComparer.OrdinalIgnoreCase.Equals(property.Key, rule.Elsa3Name))))
                ApplyNull(context, rule, rule.OnAbsent!, Elsa3ConversionDiagnostics.JsonName(rule.Elsa3Name), result, boundBy, "missing");
            ApplySlotForChildren(context, entry);
            ApplyDefaults(context, entry, properties, result);
            ApplyCustomProperties(context, entry, result);
            ApplyEntryWarnings(context, entry);
        }
        else if (context.Activity.Activities is { Count: > 0 })
        {
            context.Error(UnknownMember,
                $"Elsa 3 activity '{context.Activity.Type}' holds child activities, but the Elsa 4 activity it converts to cannot hold activities, so they have no place to go.",
                "In Elsa 3, move the child activities out of this activity (after it, for example) and run the migration again.",
                "activities");
        }

        // Structure members stay for the rewrite strategy to consume.
        foreach (var (propertyName, value) in properties)
        {
            if (entry?.FindMember(propertyName) is { Rule: Elsa3MemberRuleKind.Structure })
                result[propertyName] = value;
        }

        context.Activity.AdditionalProperties = result;
    }

    private static void ApplyRule(
        Elsa3RewriteContext context,
        Elsa3MemberRule rule,
        string propertyName,
        JsonElement value,
        Dictionary<string, JsonElement> result,
        Dictionary<string, string> boundBy)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            // Spec 267: a null output is captured by nothing, as in Elsa 3; a null input converts to what Elsa 3 ran it
            // with. A rule without OnNull (an R2 or R5 default) falls through, and ApplyDefaults emits its default.
            if (rule is { Kind: Elsa3MemberKind.Output, Rule: Elsa3MemberRuleKind.Carry })
                return;
            if (rule.OnNull is { } onNull)
            {
                ApplyNull(context, rule, onNull, propertyName, result, boundBy);
                return;
            }
        }

        var bound = Elsa3TypedValues.IsBound(value);
        var captured = Elsa3TypedValues.IsCaptured(value);
        switch (rule.Rule)
        {
            case Elsa3MemberRuleKind.Carry when rule.Kind == Elsa3MemberKind.Output:
                Add(context, rule.Elsa4Key!, propertyName, value, result, boundBy);
                if (captured && rule.WrapsResult &&
                    value.GetProperty("memoryReference").GetProperty("id").GetString() is { Length: > 0 } wrappedId)
                    context.Plan.WrappedResults[wrappedId] = Elsa3ConversionDiagnostics.NodeId(context.Activity);
                if (captured && rule.BehaviourWarning is { } outputWarning)
                    Warn(context, outputWarning, propertyName);
                break;
            case Elsa3MemberRuleKind.Carry:
            case Elsa3MemberRuleKind.DefaultFlip:
                Add(context, rule.Elsa4Key!, propertyName, value, result, boundBy);
                if (bound && rule.BehaviourWarning is { } warning && Differs(context, warning, value))
                    Warn(context, warning, propertyName);
                break;
            case Elsa3MemberRuleKind.NarrowedContract:
                if (rule.Contract == Elsa3ValueContract.ScriptBody)
                    context.Node.ScriptProperty = rule.Elsa4Key;
                if (CheckContract(context, rule, propertyName, value) is { } fitted)
                {
                    Add(context, rule.Elsa4Key!, propertyName, fitted, result, boundBy);
                    // A contract that decides its own warning (HttpResponseBody) raises it itself.
                    if (bound && rule is { Contract: Elsa3ValueContract.JsonOnly, BehaviourWarning: { } narrowedWarning })
                        Warn(context, narrowedWarning, propertyName);
                }
                break;
            case Elsa3MemberRuleKind.ChildSlot:
                if (value.ValueKind is JsonValueKind.Object)
                    context.AddChild(rule.Elsa4Key!, null, value, $"{context.Node.JsonPath}{Elsa3ConversionDiagnostics.FormatProperty(propertyName)}");
                else if (value.ValueKind is JsonValueKind.Array)
                {
                    var index = 0;
                    foreach (var item in value.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Object)
                            context.AddChild(rule.Elsa4Key!, null, item, $"{context.Node.JsonPath}{Elsa3ConversionDiagnostics.FormatProperty(propertyName)}[{index}]");
                        index++;
                    }
                }
                break;
            case Elsa3MemberRuleKind.RemovedInput:
                CheckRemoved(context, rule, propertyName, value);
                break;
            case Elsa3MemberRuleKind.LostOutput:
                ApplyLostOutput(context, rule, propertyName, value, captured, result, boundBy);
                break;
            case Elsa3MemberRuleKind.SemanticsChanged:
                if (captured && rule.Elsa4Key is { } capturedFrom)
                {
                    if (ParsedContentCapture(context, propertyName, value) is { } capture)
                        Add(context, capturedFrom, propertyName, capture, result, boundBy);
                }
                else if (captured)
                    context.Error(MemberSemanticsChanged,
                        $"Output '{propertyName}' is captured (stored in a variable, or read by another activity). The Elsa 4 output that takes its place holds something else than it held in Elsa 3, so what reads it would get another value.",
                        "In Elsa 3, remove the capture of this output and change what read the value, and run the migration again.",
                        propertyName);
                break;
            case Elsa3MemberRuleKind.UseRestriction:
                CheckUseRestriction(context, rule, propertyName, value);
                break;
            case Elsa3MemberRuleKind.Structure:
            case Elsa3MemberRuleKind.GraphLevel:
            case Elsa3MemberRuleKind.DisplayOnly:
                break;
        }
    }

    /// <summary>
    /// For an alias, a verbatim catalog key or a plan replacement: properties bind to Elsa 4 members by name,
    /// case-insensitively (FR-010). A leftover property is an unknown member, except on a replacement, whose Elsa 3
    /// workflow-as-activity node carries properties the reusable contract does not declare.
    /// </summary>
    private static void BindByName(
        Elsa3RewriteContext context,
        string propertyName,
        JsonElement value,
        Dictionary<string, JsonElement> result,
        Dictionary<string, string> boundBy)
    {
        var resolved = context.Node.Resolved!;
        var exact = resolved.Inputs.Where(input => StringComparer.Ordinal.Equals(input.Name, propertyName)).ToArray();
        var inputs = exact.Length > 0
            ? exact
            : resolved.Inputs.Where(input => StringComparer.OrdinalIgnoreCase.Equals(input.Name, propertyName) ||
                                             StringComparer.OrdinalIgnoreCase.Equals(input.ReferenceKey, propertyName)).ToArray();
        if (inputs.Length > 1)
        {
            context.Error(DuplicateInputBinding,
                $"Property '{propertyName}' matches more than one declared input: {string.Join(", ", inputs.Select(input => $"'{input.Name}'"))}. The conversion cannot tell which of them the property sets.",
                "In the Elsa 3 definition's JSON, spell the property exactly as the one input it sets, letter case included, and run the migration again.",
                propertyName);
            return;
        }

        // Spec 267 (research R-10): a null member gets no binding. Elsa 3 skipped a null workflow-as-activity member, so
        // the reusable ran with its own default, as the Elsa 4 contract's default applies now.
        var isNull = value.ValueKind == JsonValueKind.Null;
        if (inputs.Length == 1)
        {
            if (!isNull)
                Add(context, inputs[0].ReferenceKey, propertyName, value, result, boundBy);
            else if (resolved.Source != Elsa3ResolvedSource.Replacement)
                WarnNullTakesElsa4Default(context, propertyName, inputs[0]);
            return;
        }

        if (resolved.FindOutput(propertyName) is { } output)
        {
            if (!isNull)
                Add(context, output.ReferenceKey, propertyName, value, result, boundBy);
            return;
        }

        if (resolved.Source == Elsa3ResolvedSource.Replacement)
            return;

        context.Error(UnknownMember,
            $"Property '{propertyName}' fits no input or output of Elsa 4 activity '{resolved.ActivityTypeKey}', so its value has no place to go.",
            "In Elsa 3, remove the property when the activity does not need it, or rename it to the input or output of the Elsa 4 activity that it stands for, and run the migration again.",
            propertyName);
    }

    /// <summary>
    /// #3293: on an alias or a verbatim catalog key, Elsa 3 ran a null member with its own activity class's default, which
    /// the conversion cannot see. Where the Elsa 4 input declares a default, the two can differ: say which value Elsa 4 runs
    /// with and how to keep Elsa 3's.
    /// </summary>
    private static void WarnNullTakesElsa4Default(Elsa3RewriteContext context, string propertyName, InputDefinition input)
    {
        if (input.DefaultValue is not { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } elsa4Default)
            return;

        var shown = elsa4Default.ValueKind == JsonValueKind.String ? elsa4Default.GetString() : elsa4Default.GetRawText();
        context.Warning(NullTakesElsa4Default,
            $"Member '{propertyName}' is null, so Elsa 4 runs input '{input.ReferenceKey}' with its default '{shown}'. Elsa 3 ran it " +
            $"with the default of its own activity '{context.Activity.Type}', which the conversion cannot see.",
            $"If Elsa 3 ran '{propertyName}' with another value, set '{propertyName}' to that value in the Elsa 3 workflow and " +
            $"convert again, or set input '{input.ReferenceKey}' on the converted activity. If '{shown}' is what you want, nothing " +
            "needs to change.",
            propertyName);
    }

    /// <summary>Spec 267: converts a JSON null input to what Elsa 3 ran it with, by the member's recorded conversion.</summary>
    private static void ApplyNull(
        Elsa3RewriteContext context,
        Elsa3MemberRule rule,
        Elsa3NullConversion onNull,
        string propertyName,
        Dictionary<string, JsonElement> result,
        Dictionary<string, string> boundBy,
        string? sourceShape = null)
    {
        var key = rule.Elsa4Key!;
        var alias = context.Node.Resolved!.FindInput(key)?.Type.Alias ?? TypeAliasConvention.AnyAlias;
        switch (onNull.Rule)
        {
            case Elsa3NullRule.NoBinding:
                return;
            case Elsa3NullRule.TypedNull:
                Add(context, key, propertyName, Elsa3TypedValues.CreateNull(alias), result, boundBy);
                return;
            case Elsa3NullRule.Emit:
                Add(context, key, propertyName, Elsa3TypedValues.CreateLiteral(alias, LiteralNode(onNull.Value ?? string.Empty)), result, boundBy);
                context.Node.NullEmits[key] = onNull.Value ?? string.Empty;
                return;
            case Elsa3NullRule.Refuse when onNull.WhenBound is { } other &&
                !(HasSourceCorrections(rule) ? HasPotentialValue(context, other) : HasValue(context, other)):
                Add(context, key, propertyName, Elsa3TypedValues.CreateNull(alias), result, boundBy);
                return;
            case Elsa3NullRule.Refuse:
                context.Error(sourceShape is null ? NullUnconvertible : ValueOutsideContract,
                    $"Member '{propertyName}' is {sourceShape ?? "null"}. {onNull.Reason}",
                    rule.Contract == Elsa3ValueContract.NonemptyHttpStatusCodes ? StatusListGuidance :
                        $"In Elsa 3, give '{propertyName}' a value on this activity and run the migration again. When the workflow does not need the activity, remove it instead." + DeclaredOutputNames(context, propertyName),
                    propertyName);
                return;
        }
    }

    /// <summary>A JSON array or object stays JSON, so publication and graph conversion read it as a collection; anything else is text.</summary>
    private static JsonNode? LiteralNode(string value) =>
        value.TrimStart() is ['[' or '{', ..] ? JsonNode.Parse(value) : JsonValue.Create(value);

    /// <summary>
    /// Whether Elsa 3 ran the member with a value: anything but null, a literal holding null or an empty string. Unlike
    /// <see cref="Elsa3TypedValues.IsBound"/>, a literal <c>{}</c>, <c>[]</c> or <c>null</c> text is a value, as Elsa 3
    /// sent it.
    /// </summary>
    private static bool HasValue(Elsa3RewriteContext context, string elsa3Name) =>
        context.Activity.AdditionalProperties.Any(property =>
            StringComparer.OrdinalIgnoreCase.Equals(property.Key, elsa3Name) &&
            property.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) &&
            !Elsa3TypedValues.IsNullLiteral(property.Value) &&
            !(Elsa3TypedValues.TryGetLiteral(property.Value, out var literal) && string.IsNullOrEmpty(literal)));

    private static void Add(
        Elsa3RewriteContext context,
        string key,
        string propertyName,
        JsonElement value,
        Dictionary<string, JsonElement> result,
        Dictionary<string, string> boundBy)
    {
        if (boundBy.TryGetValue(key, out var other))
        {
            context.Error(DuplicateInputBinding,
                $"Properties '{other}' and '{propertyName}' both set the same Elsa 4 member (an input or an output), '{key}', so the conversion cannot tell which value to use.",
                "In the Elsa 3 definition's JSON, keep one of the two properties on this activity and remove the other, and run the migration again.",
                propertyName);
            return;
        }

        boundBy[key] = propertyName;
        result[key] = value;
        if (!StringComparer.Ordinal.Equals(key, propertyName))
            context.Node.SourceNames[key] = propertyName;
    }

    private static void ApplySlotForChildren(Elsa3RewriteContext context, Elsa3ActivityMapEntry entry)
    {
        var children = context.Activity.Activities;
        if (children is null || children.Count == 0)
            return;

        // Only the modelled `activities` list is here; port children were appended by AddChild and already have a slot.
        var assigned = context.Node.Slots.Select(slot => slot.Child).OfType<Elsa3Activity>().ToHashSet(ReferenceEqualityComparer.Instance);
        var modelled = children.Where(child => !assigned.Contains(child)).ToArray();
        if (modelled.Length == 0)
            return;

        var rule = entry.FindMember("Activities");
        if (rule is not { Rule: Elsa3MemberRuleKind.ChildSlot })
        {
            context.Error(UnknownMember,
                $"Elsa 3 activity '{context.Activity.Type}' holds child activities in its 'activities' list, but the conversion knows no place for them on the Elsa 4 activity.",
                "In Elsa 3, move the child activities out of this activity (after it, for example) and run the migration again.",
                "activities");
            return;
        }

        var insertAt = 0;
        foreach (var child in modelled)
            context.Node.Slots.Insert(insertAt++, new Elsa3SlotChild(rule.Elsa4Key!, null, child));
    }

    private static void ApplyDefaults(
        Elsa3RewriteContext context,
        Elsa3ActivityMapEntry entry,
        IReadOnlyCollection<KeyValuePair<string, JsonElement>> properties,
        Dictionary<string, JsonElement> result)
    {
        foreach (var rule in entry.Members)
        {
            // A removed input whose Elsa 4 behaviour differs from Elsa 3's default warns when absent too (for example
            // DisableAuthorizationHeaderValidation: Elsa 3 validated by default, Elsa 4 never does).
            if (rule is { Rule: Elsa3MemberRuleKind.RemovedInput, BehaviourWarning: not null } &&
                !properties.Any(property => StringComparer.OrdinalIgnoreCase.Equals(property.Key, rule.Elsa3Name)))
            {
                CheckRemoved(context, rule, Elsa3ConversionDiagnostics.JsonName(rule.Elsa3Name), default);
                continue;
            }

            if (rule.Elsa3Default is not { ValueKind: JsonValueKind.String } elsa3Default || rule.Elsa4Key is null)
                continue;
            if (rule.Rule is not (Elsa3MemberRuleKind.DefaultFlip or Elsa3MemberRuleKind.NarrowedContract))
                continue;
            if (rule.Kind == Elsa3MemberKind.CustomProperty)
                continue;
            // A typed null is the conversion of a null member (spec 267); only the member pass writes one.
            if (result.TryGetValue(rule.Elsa4Key, out var existing) &&
                (Elsa3TypedValues.IsBound(existing) || Elsa3TypedValues.IsNullLiteral(existing) || context.Node.NullEmits.ContainsKey(rule.Elsa4Key)))
                continue;
            if (rule.WhenBound is { } other &&
                !properties.Any(property => StringComparer.OrdinalIgnoreCase.Equals(property.Key, other) && Elsa3TypedValues.IsBound(property.Value)))
                continue;

            var input = context.Node.Resolved!.FindInput(rule.Elsa4Key);
            result[rule.Elsa4Key] = Elsa3TypedValues.CreateLiteral(input?.Type.Alias ?? "String", elsa3Default.GetString()!);
        }
    }

    private static void ApplyCustomProperties(Elsa3RewriteContext context, Elsa3ActivityMapEntry entry, Dictionary<string, JsonElement> result)
    {
        var custom = context.Activity.CustomProperties;
        var canStartWorkflow = custom?.CanStartWorkflow ?? false;
        var rule = CanStartWorkflowRule(entry);
        var literal = canStartWorkflow ? "true" : "false";
        switch (rule?.Rule)
        {
            case Elsa3MemberRuleKind.Carry:
                if (canStartWorkflow)
                    result[rule.Elsa4Key!] = Elsa3TypedValues.CreateLiteral("Boolean", literal);
                break;
            case Elsa3MemberRuleKind.DefaultFlip:
                result[rule.Elsa4Key!] = Elsa3TypedValues.CreateLiteral("Boolean", literal);
                break;
            case Elsa3MemberRuleKind.UseRestriction:
                if (!string.Equals(rule.Elsa3Default?.GetString(), literal, StringComparison.OrdinalIgnoreCase))
                    context.Error(NoCounterpart,
                        $"Elsa 3 activity '{context.Activity.Type}' has 'Can start workflow' off, so it does not start the workflow: it waits where the workflow reaches it. The Elsa 4 activity can only start a workflow; it cannot wait in the middle of one.",
                        "In Elsa 3, turn 'Can start workflow' on when the workflow should start at this activity, or replace the activity with one that can wait in the middle of a workflow (a Delay for a wait on time, for example), and run the migration again.",
                        "customProperties.canStartWorkflow");
                break;
            // A non-trigger: Elsa 3 only uses the flag to pick a flowchart's start when no trigger fired. Graph
            // conversion reads it for the start node; the Elsa 4 activity gets nothing.
        }

        if (custom?.RunAsynchronously == true)
            context.Error(RemovedInputBound,
                $"Elsa 3 activity '{context.Activity.Type}' has runAsynchronously on, so Elsa 3 ran it in the background. Elsa 4 has no such setting on an activity.",
                "In Elsa 3, turn runAsynchronously off on this activity (customProperties.runAsynchronously in the definition's JSON) and run the migration again.",
                "customProperties.runAsynchronously");
    }

    /// <summary>The entry's <c>customProperties.canStartWorkflow</c> rule; only Elsa 3 triggers declare one.</summary>
    private static Elsa3MemberRule? CanStartWorkflowRule(Elsa3ActivityMapEntry entry) =>
        entry.Members.FirstOrDefault(member =>
            member.Kind == Elsa3MemberKind.CustomProperty &&
            StringComparer.OrdinalIgnoreCase.Equals(member.Elsa3Name, "CanStartWorkflow"));

    /// <summary>
    /// Whether the node is not a trigger, so its <c>canStartWorkflow</c> flag can only pick a flowchart's start: its map
    /// entry says so; without one, the catalog activity an alias or catalog key resolved it to is not a trigger, or it is
    /// a replacement, which always targets a reusable graph activity, never a trigger (#6312). An unresolved node is not
    /// known to be a non-trigger.
    /// </summary>
    internal static bool IsNonTrigger(Elsa3NodePlan? node) => node?.Resolved switch
    {
        { Entry: { } entry } => IsNonTrigger(entry),
        { Source: Elsa3ResolvedSource.Alias or Elsa3ResolvedSource.Verbatim, IsTrigger: false } => true,
        { Source: Elsa3ResolvedSource.Replacement } => true,
        _ => false
    };

    /// <summary>Whether a map entry is for a non-trigger: it declares no <c>canStartWorkflow</c> rule.</summary>
    internal static bool IsNonTrigger(Elsa3ActivityMapEntry? entry) =>
        entry is not null && CanStartWorkflowRule(entry) is null;

    private static void ApplyEntryWarnings(Elsa3RewriteContext context, Elsa3ActivityMapEntry entry)
    {
        foreach (var code in entry.BehaviourWarnings)
        {
            if (code == BreakStopsAtParallel &&
                !context.Ancestors().Any(ancestor => ancestor.Resolved?.ActivityTypeKey == ParallelTypeKey))
                continue;
            if (code == HttpOutcomeSingle && !HasFlowchartDoneConnection(context))
                continue;
            if (code == WaitedChildCancelledWithParent && NeverWaits(context, entry))
                continue;
            Warn(context, code, null);
        }
    }

    /// <summary>
    /// Whether a member's warning says something about this node. A warning is raised only where Elsa 4 can behave
    /// differently from Elsa 3 (Joey, 2026-12-10); a finding on a node that is the same in both is noise.
    /// </summary>
    private static bool Differs(Elsa3RewriteContext context, string code, JsonElement value)
    {
        // A For step that is a number other than 0 runs the same in both. A 0 or an expression may fail in Elsa 4.
        if (code == ForZeroStepFaults)
            return !(Elsa3TypedValues.TryGetLiteral(value, out var step) && long.TryParse(step, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number) && number != 0);
        return true;
    }

    /// <summary>
    /// Whether the node certainly does not wait for the child it starts, so nothing is cancelled with it. Execute
    /// Workflow always waits (spec 1245 FR-008). A wait given by an expression may wait.
    /// </summary>
    private static bool NeverWaits(Elsa3RewriteContext context, Elsa3ActivityMapEntry entry)
    {
        if (entry.Elsa3TypeName == "Elsa.ExecuteWorkflow") return false;
        // Elsa 3's default: Dispatch Workflow does not wait, Bulk Dispatch Workflows waits.
        if (!context.TryGetProperty("WaitForCompletion", out _, out var wait)) return entry.Elsa3TypeName == "Elsa.DispatchWorkflow";
        if (wait.ValueKind == JsonValueKind.Null || Elsa3TypedValues.IsNullLiteral(wait)) return true;
        // Only a literal false is certain; anything else is warned of.
        return Elsa3TypedValues.TryGetLiteral(wait, out var literal) && bool.TryParse(literal, out var waits) && !waits;
    }

    /// <summary>
    /// Spec 1250 FR-014 … FR-016: Elsa 3's <c>ParsedContent</c> was the response body parsed by the response content type
    /// and the capture's type. An untyped (Object) capture got parsed JSON for a JSON response, so it becomes a
    /// <c>ResponseBody</c> capture with a <c>Json</c> conversion; it differs for an empty or non-JSON response and for a
    /// JSON body under a non-JSON content type, which the warning states. A String capture converts to
    /// <c>ResponseBody</c> as it is, the body as text, with a warning that names the three cases in which Elsa 3 stored
    /// something else (decided 2026-12-07). A workflow variable of any other type, and a capture into anything that is
    /// not a workflow variable, are refused.
    /// </summary>
    private static JsonElement? ParsedContentCapture(Elsa3RewriteContext context, string propertyName, JsonElement value)
    {
        var memoryId = value.TryGetProperty("memoryReference", out var reference) && reference.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
            ? id.GetString()
            : null;
        var variable = context.Plan.WorkflowVariables.Keys.FirstOrDefault(candidate => StringComparer.Ordinal.Equals(candidate.Id, memoryId));
        if (variable is null)
        {
            // Read through the producer's result, a reader would get ResponseBody's text where Elsa 3 gave the parsed value.
            context.Error(MemberSemanticsChanged,
                $"Output '{propertyName}' is captured into '{memoryId}', which is not a workflow variable. Elsa 3 parsed the response for it; Elsa 4 returns the response body as text, and parses it only when captured into a workflow variable.",
                "In Elsa 3, capture ParsedContent into a workflow variable of type Object (the body parsed as JSON) or String (the body as text), or remove the capture, and run the migration again.",
                propertyName);
            return null;
        }

        var declared = variable.IsArray ? string.Empty : Elsa3TypedValues.SimpleTypeName(variable.TypeName ?? string.Empty);
        if (!variable.IsArray && (declared.Length == 0 || TypeAliasConvention.IsAny(declared) || declared is "ExpandoObject" or "JsonElement" or "JsonNode"))
        {
            context.Warning(HttpParsedContentJson,
                $"Output '{propertyName}' is captured into variable '{variable.Name}' as the response body parsed as JSON, whatever the response content type. Elsa 3 chose by content type, and Elsa 4 cannot: an empty body or one that is not valid JSON faults the capture, where Elsa 3 returned null (empty body), the text (text responses) or a file (other content types); and a JSON body served as text/plain or without a content type is now parsed into an object, where Elsa 3 returned the text.",
                "No action is needed when the endpoint always answers with a JSON body and a JSON content type. " +
                "When it can answer with an empty body, XML, plain text or a file, no change in the Elsa 3 workflow keeps this capture for such an answer: in Elsa 3, remove the capture and what reads it, " +
                "or make the call in a custom activity of your own that an Elsa 4 activity replaces.",
                propertyName);
            return Elsa3TypedValues.WithMarker(value, Elsa3TypedValues.ConversionMarker, "Json");
        }

        if (!variable.IsArray && declared.Equals("String", StringComparison.OrdinalIgnoreCase))
        {
            // Decided 2026-12-07: a String capture converts to ResponseBody as text, which is what Elsa 3 stored for a
            // JSON, XML, text/plain or text/html answer with a body. No change in the Elsa 3 workflow could make a
            // refusal go away, so it converts and the warning names where the two differ, for the migrator to judge.
            context.Warning(HttpParsedContentText,
                $"Output '{propertyName}' is captured into String variable '{variable.Name}' as the response body as text, which Elsa 4 gives for every response. " +
                "Elsa 3 stored the same text for an answer with a body whose content type holds 'json' or 'xml' or is text/plain or text/html. It differs in three cases. " +
                "(a) An empty body: Elsa 3 stored null, Elsa 4 stores an empty text (''). " +
                "(b) Any other content type (text/csv, a download), or an answer without a Content-Type header: Elsa 3 stored a file object (the content as a stream, a file name and the content type), Elsa 4 stores the body as text. " +
                "(c) A Content-Type that names a charset other than UTF-8: Elsa 3 read the bytes as UTF-8 all the same (or by their byte order mark); Elsa 4 reads them in the named charset, and fails the activity when the host does not know that charset (windows-1252, for example, on a host that has not registered the code page encodings).",
                ParsedContentTextGuidance(variable.Name),
                propertyName);
            return value;
        }

        context.Error(MemberSemanticsChanged,
            $"Output '{propertyName}' is captured into variable '{variable.Name}' of type '{(variable.IsArray ? variable.TypeName + "[]" : variable.TypeName)}'. Elsa 3 parsed the response into that type; Elsa 4 returns the response body as text.",
            ParsedContentGuidance(variable.Name, variable.IsArray ? variable.TypeName + "[]" : variable.TypeName ?? "its type"),
            propertyName);
        return null;
    }

    /// <summary>
    /// Spec 1250 FR-018: only a non-flow SendHttpRequest connected from its Done port in a Flowchart behaves differently
    /// for a non-2xx response; a flow node always has expected codes, and a Sequence continues whatever the outcome.
    /// </summary>
    private static bool HasFlowchartDoneConnection(Elsa3RewriteContext context) =>
        StringComparer.Ordinal.Equals(context.Activity.Type, "Elsa.SendHttpRequest") &&
        context.Node.Parent is { } parent &&
        (parent.Connections ?? []).Any(connection =>
            connection?.Source is { } source &&
            (StringComparer.Ordinal.Equals(source.Activity, context.Activity.Id) ||
             StringComparer.Ordinal.Equals(source.Activity, Elsa3ConversionDiagnostics.NodeId(context.Activity))) &&
            // A connection without a source port leaves from Done, as graph conversion reads it.
            (string.IsNullOrWhiteSpace(source.Port) || StringComparer.OrdinalIgnoreCase.Equals(source.Port, "Done")));

    private static void ApplyLostOutput(
        Elsa3RewriteContext context,
        Elsa3MemberRule rule,
        string propertyName,
        JsonElement value,
        bool captured,
        Dictionary<string, JsonElement> result,
        Dictionary<string, string> boundBy)
    {
        if (!captured)
            return;

        if (context.Node.LoopVariables.TryGetValue(propertyName, out _) ||
            context.Node.Resolved!.Entry?.Rewrite == Elsa3NodeRewriteKind.LoopVariableReferences &&
            StringComparer.OrdinalIgnoreCase.Equals(rule.Elsa3Name, "CurrentValue"))
        {
            // Lowered by the loop-variable rewrite: references to it become the loop's scoped variable.
            result[propertyName] = value;
            return;
        }

        if (rule.Projection is { } projection && !projection.Contains('.'))
        {
            Add(context, projection, propertyName, value, result, boundBy);
            return;
        }

        var lostMessage = rule.LostMessage is { } message ? string.Format(System.Globalization.CultureInfo.InvariantCulture, message, propertyName)
            : rule.Projection is null
                ? $"Output '{propertyName}' is captured (stored in a variable, or read by another activity), but Elsa 4 activity '{context.Node.Resolved!.ActivityTypeKey}' has no output of that name."
                : $"Output '{propertyName}' is captured (stored in a variable, or read by another activity). In Elsa 4 the value is not an output of its own: it is a part of output '{rule.Projection.Split('.')[0]}' ({rule.Projection}), and the conversion cannot yet take one part out of an output.";
        var lostGuidance = rule.LostGuidance ?? (rule.Projection is null
            ? "In Elsa 3, remove the capture of this output and change what read the value to get it another way, and run the migration again."
            : $"Capture output '{rule.Projection.Split('.')[0]}' instead, and read {rule.Projection} from it in the expression that uses the value.");

        // #6418: the value never outlived a burst of execution, so a capture nothing reads is dropped. Value-flow lowering
        // sees every read of the slot and refuses each, or this capture where it cannot.
        if (rule.DropWhenUnread)
        {
            context.Plan.DroppedCaptures.Add(new Elsa3DroppedCapture(
                value.GetProperty("memoryReference").GetProperty("id").GetString()!, Elsa3ConversionDiagnostics.NodeId(context.Activity),
                Elsa3ConversionDiagnostics.Error(context.Plan, context.Node, OutputNotRepresentable, lostMessage, lostGuidance, propertyName)));
            return;
        }

        context.Error(OutputNotRepresentable, lostMessage, lostGuidance, propertyName);
    }

    internal static void CheckRemoved(Elsa3RewriteContext context, Elsa3MemberRule rule, string propertyName, JsonElement value)
    {
        var expected = rule.Elsa3Default is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;
        var matches = !Elsa3TypedValues.IsBound(value)
            ? expected is null || string.Equals(expected, "false", StringComparison.OrdinalIgnoreCase)
            : Elsa3TypedValues.TryGetLiteral(value, out var literal) &&
              (expected is null ? Elsa3TypedValues.IsEmptyLiteral(literal) : string.Equals(literal?.Trim(), expected, StringComparison.OrdinalIgnoreCase));

        if (rule.BehaviourWarning is { } warning)
        {
            // Removed whatever its value; Elsa 4 behaves as the default, so only a difference is worth a warning.
            if (!matches)
                Warn(context, warning, propertyName);
            return;
        }

        if (!matches)
            context.Error(RemovedInputBound,
                Elsa3TypedValues.IsExpression(value)
                    ? $"Input '{propertyName}' does not exist on the Elsa 4 activity, so its value would be lost. Here an expression gives the value, and the conversion does not run expressions, so it cannot tell whether the value is the Elsa 3 default."
                    : $"Input '{propertyName}' does not exist on the Elsa 4 activity, so its value would be lost. Here it is set to something other than its Elsa 3 default, so the conversion does not drop it on its own.",
                (expected is null ? "Clear the input before converting." : $"Set the input to '{expected}' or clear it before converting.") + RemovedInputLoss(propertyName),
                propertyName);
    }

    /// <summary>What clearing a removed input loses, where that is known, so the author can decide without the Elsa 3 source.</summary>
    private static string RemovedInputLoss(string propertyName) => StringComparer.OrdinalIgnoreCase.Equals(propertyName, "StartNewTrace")
        ? " What is lost: Elsa 3 used this input only for distributed tracing (OpenTelemetry), to give the workflow it started a trace of its own instead of a place in the trace of the workflow that started it. " +
          "It changed nothing in what either workflow does, in the inputs or in the result, so clearing it is safe for the workflow's behaviour. Elsa 4 has no such setting."
        : StringComparer.OrdinalIgnoreCase.Equals(propertyName, "SinkNames")
            ? LogSinksGuidance
            : string.Empty;

    /// <summary>Spec 1254 FR-018: what a Log step's named sinks did, and what replaces them. It never quotes the names.</summary>
    internal const string LogSinksGuidance =
        " What Elsa 3 did: it wrote the entry only to the log sinks named here (sinks of the LoggingFramework configuration, each with its own file or console, minimum level and category filters). " +
        "Elsa 4 has no named sinks: a Log step writes to the host's own logging, where the destination is chosen by the entry's category. " +
        "Change in Elsa 3: clear Sinks on the step, and when the entry must reach a destination of its own, give the step a category of its own; then run the migration again. " +
        "Before: Log 'AcmeAuditOrder' with Sinks 'AcmeAuditFile' and Category 'Process'. After: Log 'AcmeAuditOrder' with no Sinks and Category 'Acme.Audit'. " +
        "Then route the category 'Acme.Audit' in the Elsa 4 host's logging configuration to the destination the sink wrote to. " +
        "Check: after the change the Elsa 3 step writes to the host's default sinks, and in Elsa 4 the entry arrives where the named sink wrote.";

    /// <summary>For a Set Output without a name: the names the workflow declares, so the author can pick one from the report alone.</summary>
    private static string DeclaredOutputNames(Elsa3RewriteContext context, string propertyName)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(propertyName, "OutputName"))
            return string.Empty;

        var names = (context.Plan.Definition.Outputs ?? []).Select(output => $"'{output.Name}'").ToArray();
        return names.Length == 0
            ? " This workflow declares no outputs, so there is no name to give: declare the output first, or remove the activity."
            : $" The value is the name of one of the outputs this workflow declares: {string.Join(", ", names)}. Which one this activity was meant to set is not in the export; decide it from the value the activity sets.";
    }

    private static void CheckUseRestriction(Elsa3RewriteContext context, Elsa3MemberRule rule, string propertyName, JsonElement value)
    {
        var required = rule.Elsa3Default is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;
        // An empty Flowchart or Sequence is what the Elsa 3 designer writes for a port nobody touched. Elsa 3 completes
        // it at once and then completes this activity, exactly as it does for a port that holds nothing, so it is unset.
        var holdsActivity = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("type", out _) && !IsEmptyContainer(value) ||
                            value.ValueKind == JsonValueKind.Array && value.EnumerateArray().Any(item =>
                                item.ValueKind == JsonValueKind.Object &&
                                (item.TryGetProperty("activity", out var activity) && activity.ValueKind == JsonValueKind.Object && !IsEmptyContainer(activity) ||
                                 item.TryGetProperty("type", out _) && !IsEmptyContainer(item)));
        var fits = required is null
            ? !holdsActivity
            : Elsa3TypedValues.TryGetLiteral(value, out var literal) && string.Equals(literal, required, StringComparison.OrdinalIgnoreCase);
        if (!fits)
            context.Error(NoCounterpart,
                required is null
                    ? $"Port '{propertyName}' holds an activity, which Elsa 3 ran inside this activity. The Elsa 4 activity cannot hold activities."
                    : $"Member '{propertyName}' is not '{required}'. Elsa 4 has this activity only with '{propertyName}' set to '{required}'.",
                required is null
                    ? "Elsa 3 ran the activities a port holds when the response matched that port, and completed Send HTTP Request when they finished. The Elsa 4 activity runs nothing itself; it leaves through an outcome, and the flowchart connects what runs next. " +
                      "In Elsa 3, inside a Flowchart, replace this activity with Flow Send HTTP Request (same inputs, the same expected status codes, and the same captures), put the activities the port holds on the flowchart, connect the matching outcome to the first of them, and run the migration again. " +
                      "The outcome is the status code for an expected status code ('404'), 'Unmatched status code', 'Failed to connect' or 'Timeout'. " +
                      "Before: Send HTTP Request, with 'Notify Acme' inside its port for status 404. After: Flow Send HTTP Request, outcome '404' connected to 'Notify Acme'. " +
                      "Check two things. First, what ran after Send HTTP Request in Elsa 3 ran in every case: once the matching port's activities had finished, after a response whose port was empty, and after a connection failure or a timeout. " +
                      "Flow Send HTTP Request leaves through one of the outcomes above for each of those cases, so connect the last moved activity of each port to what ran next, and connect to it every outcome above that has no moved activities ('Failed to connect' and 'Timeout' included). " +
                      "Do not connect outcome 'Done' to it as well: 'Done' leaves on every response, together with the status outcome, so what follows would start before the moved activities have finished. " +
                      "Only when the activity has no expected status codes is there no status outcome: 'Done' is then the one outcome of a response, so connect 'Done' to the moved activities of the unmatched port, or to what ran next when that port is empty. " +
                      "Second, when the port's activities do not have to run at all, empty the port in Elsa 3 instead: an empty port converts."
                    : $"In Elsa 3, set '{propertyName}' to '{required}' when the activity can work that way, or replace the activity with one that does what it did here, and run the migration again.",
                propertyName);
    }

    /// <summary>
    /// What to change in Elsa 3 for a ParsedContent capture that does not convert: one into a variable that is neither
    /// Object (spec 1250, decision 3: the response body parsed as JSON) nor String (the response body as text).
    /// </summary>
    private static string ParsedContentGuidance(string variableName, string variableType) =>
        $"In Elsa 3, change the type of variable '{variableName}' from {variableType} to Object and run the migration again; the capture then converts, as the response body parsed as JSON. " +
        "Before: variable 'AcmeOrderResponse' of type AcmeOrder captures ParsedContent. " +
        "After: variable 'AcmeOrderResponse' of type Object captures ParsedContent. " +
        $"Check two things. First, every reader of '{variableName}': it now gets the parsed JSON value (an object, a list, a number, a text), in Elsa 3 as well, so change each reader to use that value, " +
        "or to make the text it needs with 'JSON.stringify(...)'. " +
        "Second, what the endpoint answers: this change is right only when it always answers with JSON. " +
        "In Elsa 3 the output was null for an empty body, the text for a text/plain or text/html answer and a file for any other content type that is not JSON or XML, and the variable was given that value; for an XML answer it tried to read the XML as the variable's type and gave no text; " +
        "in Elsa 4 the capture reads the body as JSON, and an empty body or one that is not JSON fails the activity. When it can answer with an empty body, XML, plain text or a file, there is no conversion for this capture: " +
        "in Elsa 3, remove the capture and what reads it, or make the call in a custom activity of your own that an Elsa 4 activity replaces.";

    /// <summary>
    /// ParsedContent into a String variable converts to the body as text. The guidance says what to check in the
    /// readers of the variable for the three cases the warning names, and asks for no change otherwise.
    /// </summary>
    private static string ParsedContentTextGuidance(string variableName) =>
        "No action is needed when the endpoint always answers with a body, in UTF-8, with a JSON, XML, text/plain or text/html content type. " +
        $"Otherwise check every reader of '{variableName}', and make the change in the Elsa 3 workflow, then run the migration again. " +
        "(a) The endpoint can answer with an empty body: a reader that tests for null no longer sees the empty answer. " +
        "Before: 'if (getAcmeBody() == null) { return \"no answer\"; }'. After: 'if (!getAcmeBody()) { return \"no answer\"; }', which holds for null in Elsa 3 and for the empty text in Elsa 4. " +
        "A reader that already tests for a falsy value ('if (!getAcmeBody())', 'getAcmeBody() || \"\"') needs no change. " +
        "(b) The endpoint can answer with another content type, or without one: a reader that used the file (its stream, file name or content type) gets the body text instead, and no change in Elsa 3 keeps the file. " +
        "Remove that reader in Elsa 3 when the text is enough, or make the call in a custom activity of your own that an Elsa 4 activity replaces. " +
        "(c) The endpoint names a charset other than UTF-8: Elsa 4 gives the text in that charset, where Elsa 3 gave the bytes read as UTF-8; a reader that repaired those characters must stop doing so. " +
        "For a charset the Elsa 4 host does not know, the activity fails: have the host register the code page encodings, or have the endpoint answer in UTF-8. " +
        $"An option, not a need: when the endpoint always answers with JSON and the readers want the parsed value, change the type of variable '{variableName}' from String to Object in Elsa 3; the capture then converts as the response body parsed as JSON, " +
        "and a reader changes from 'JSON.parse(getAcmeBody()).orderId' to 'getAcmeBody().orderId'. Do not do that for an endpoint that can answer with an empty body or with a body that is not JSON: such an answer then fails the capture.";

    /// <summary>
    /// A workflow to start that an expression chooses (spec 1255 FR-019). It converts as it is. The texts repeat what
    /// Elsa 4 tells the author of such a step, for the engineer who migrates it, and never quote the expression.
    /// </summary>
    internal const string ComputedTargetMessage =
        "chooses the workflow to start with an expression. Elsa 4 chooses the workflow when the step runs, as Elsa 3 did, and starts the version that is published at that moment; " +
        "a literal id keeps the version that was published when this workflow was published. " +
        "The expression can start any workflow published in the tenant, as in Elsa 3, so a value taken from a request or from data lets the caller choose the workflow. " +
        "The conversion could not check the workflow or the inputs passed to it, because it cannot know which workflow the expression gives";

    internal const string ComputedTargetGuidance =
        "Check two things for every workflow the expression can name. (1) It is published in the Elsa 4 host under the same definition id. " +
        "(2) It declares every input this step passes, spelled exactly as declared: Elsa 3 ignored a name the workflow did not declare and matched names in any letter case; Elsa 4 faults the step. " +
        "Example: an expression that reads a setting which is 'acme-handle-order' or 'acme-handle-return' needs both workflows published in Elsa 4, and both must declare the inputs passed. " +
        "A value that names no published workflow faults the step, as in Elsa 3. Elsa 4 shows the same warning ('DispatchWorkflow/ComputedTarget') on the converted step.";

    private static bool IsEmptyContainer(JsonElement activity) =>
        activity.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
        type.GetString() is "Elsa.Flowchart" or "Elsa.Sequence" &&
        (!activity.TryGetProperty("activities", out var activities) || activities.ValueKind == JsonValueKind.Null ||
         activities.ValueKind == JsonValueKind.Array && activities.GetArrayLength() == 0);

    /// <summary>R5: returns the value to store when it provably fits the narrower contract, else reports and returns null.</summary>
    private static JsonElement? CheckContract(Elsa3RewriteContext context, Elsa3MemberRule rule, string propertyName, JsonElement value)
    {
        if (rule.Contract == Elsa3ValueContract.ForEachCollection && IsElsa3CollectionValue(value))
            return CheckForEachCollection(context, propertyName, value);
        if (rule.Contract == Elsa3ValueContract.HttpHeaderMap)
            return CheckHttpHeaderMap(context, propertyName, value);
        if (rule.Contract == Elsa3ValueContract.DispatchInputs)
            return CheckDispatchInputs(context, rule, propertyName, value);
        if (rule.Contract == Elsa3ValueContract.HttpEndpointMethods)
            return CheckHttpEndpointMethods(context, propertyName, value);
        if (CheckFocusedContract(context, rule, propertyName, value, out var focused))
            return focused;
        if (!Elsa3TypedValues.IsBound(value))
            return value;

        var isLiteral = Elsa3TypedValues.TryGetLiteral(value, out var literal);
        var alias = Elsa3TypedValues.TypeAlias(value);
        switch (rule.Contract)
        {
            case Elsa3ValueContract.LiteralOnly:
                return isLiteral
                    ? value
                    : Outside("is not a fixed value: an expression or a variable gives it. Elsa 4 needs a fixed value here, because it reads this input once, when the workflow is published, and not each time the workflow runs", "In Elsa 3, replace the expression with the fixed value it gives, and run the migration again. Example: an expression that always returns 'acme-orders' becomes the text acme-orders.");
            case Elsa3ValueContract.DispatchTarget:
                if (isLiteral)
                    return value;
                // A blank script gives null in Elsa 3, which names no workflow: the activity faulted every time it ran.
                if (IsBlankExpression(value))
                    return Outside("has an empty expression, which names no workflow", "In Elsa 3, set it to the definition id of the workflow to start, as fixed text (for example 'acme-credit-check') or as an expression that returns that id, and run the migration again.");
                // Bound, but to no script: only a memory reference captures it.
                if (!Elsa3TypedValues.IsExpression(value))
                    return Outside("is neither a literal id nor an expression that gives one", "In Elsa 3, set it to the definition id of the workflow to start, as fixed text (for example 'acme-credit-check') or as an expression that returns that id, and run the migration again.");
                context.Warning(DispatchTargetComputed, $"Input '{propertyName}' {ComputedTargetMessage}.", ComputedTargetGuidance, propertyName);
                return value;
            case Elsa3ValueContract.StringOnly:
                if (isLiteral || string.Equals(alias, "String", StringComparison.OrdinalIgnoreCase))
                    return value;
                return Outside($"is given by an expression whose declared type is '{alias}'. Elsa 4 takes text (String) for this input", "In Elsa 3, make the expression return text, for example 'return String(getAcmeCount());', set the input's type to String, and run the migration again.");
            case Elsa3ValueContract.JsonOnly:
                if (isLiteral)
                    return IsJson(literal) ? value : Outside("is a fixed text that is not valid JSON. Elsa 4 reads this input as JSON", "In Elsa 3, write the value as JSON, such as {\"orderId\": 42}, and run the migration again.");
                // An Elsa 3 declaration names the dynamic kind "Object"; it reads as Any (spec 1228 FR-018).
                if (alias is null || TypeAliasConvention.IsAny(alias) || alias is "JsonElement" or "JsonNode" or "JsonObject" or "ExpandoObject" or "IDictionary" or "Dictionary" or "ObjectDictionary")
                    return value;
                return Outside($"is given by an expression whose declared type is '{alias}'. Elsa 4 reads this input as JSON, which needs the type Object", "In Elsa 3, make the expression return an object, such as 'return { orderId: 42 };', set the input's type to Object, and run the migration again.");
            case Elsa3ValueContract.EnumNameToInt:
                if (isLiteral)
                {
                    if (int.TryParse(literal, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                        return value;
                    if (Enum.TryParse<HttpStatusCode>(literal, ignoreCase: true, out var status))
                        return Elsa3TypedValues.WithLiteral(value, ((int)status).ToString(CultureInfo.InvariantCulture));
                    return Outside("is not an HTTP status code: its value is neither a number, such as 404, nor a status name, such as NotFound", "In Elsa 3, set it to the number of the status code, such as 404, and run the migration again.");
                }
                if (alias is "Int32" or "Int64" or "Int16")
                    return value;
                return Outside($"is given by an expression whose declared type is '{alias}'. Elsa 4 takes the status code as a whole number", "In Elsa 3, make the expression return the number of the status code, such as 'return 404;', set the input's type to Int32, and run the migration again.");
            case Elsa3ValueContract.SecretReferenceOnly:
                return Outside("holds a credential as a fixed value or an expression. Elsa 4 takes a credential only as a reference to a secret (a value the host keeps outside the workflow), so that the credential cannot be read from the workflow", "In Elsa 3, clear this input and run the migration again. Then store the credential as a secret in the Elsa 4 host, and select that secret for this input on the converted activity.");
            case Elsa3ValueContract.LiteralTimeSpanToString:
                if (isLiteral && TimeSpan.TryParse(literal, CultureInfo.InvariantCulture, out var span))
                    return Elsa3TypedValues.CreateLiteral("String", span.ToString("c", CultureInfo.InvariantCulture));
                return Outside("is not a fixed time span. Elsa 4 needs one here, written as hours:minutes:seconds", "In Elsa 3, set it to a fixed time span, such as 00:05:00 for five minutes, and run the migration again.");
            case Elsa3ValueContract.HttpMethodSupported:
                if (isLiteral && literal?.Trim().ToUpperInvariant() is "PATCH" or "OPTIONS")
                {
                    // The method named is the converter's own spelling of the two it refuses, never the input text.
                    var method = literal.Trim().ToUpperInvariant() == "PATCH" ? "PATCH" : "OPTIONS";
                    context.Error(NoCounterpart,
                        $"HTTP method {method} has no Elsa 4 counterpart; Elsa 4 sends GET, POST, PUT, DELETE and HEAD.",
                        $"In Elsa 3, change the method to GET, POST, PUT, DELETE or HEAD when the endpoint accepts one of them, and run the migration again. When the endpoint accepts {method} only, make the call in a custom activity of your own that an Elsa 4 activity replaces.",
                        propertyName);
                    return null;
                }
                return value;
            case Elsa3ValueContract.HttpResponseBody:
                return CheckHttpResponseBody(context, propertyName, value, isLiteral, alias);
            case Elsa3ValueContract.HttpResponseContentType:
                return IsBlankExpression(value) ? null : value;
            default:
                return value;
        }

        JsonElement? Outside(string reason, string guidance)
        {
            context.Error(ValueOutsideContract, $"Input '{propertyName}' {reason}.", guidance, propertyName);
            return null;
        }
    }

    /// <summary>
    /// Elsa 3 sent text as is and serialized any other value as JSON when the content type was unset (inferred
    /// <c>application/json</c>) or exactly a type its JSON writer handled; otherwise it sent the value's type name.
    /// Elsa 4 sends text as is and any other value as JSON, so only the JSON cases convert faithfully. A script with a
    /// typed declaration (<c>String</c>, <c>Int32</c>, …) passes here and is refused by value-flow lowering (FR-013),
    /// because Elsa 3 converted its result to that type.
    /// </summary>
    private static JsonElement? CheckHttpResponseBody(
        Elsa3RewriteContext context, string propertyName, JsonElement value, bool isLiteral, string? alias)
    {
        if (isLiteral || string.Equals(alias, "String", StringComparison.OrdinalIgnoreCase))
            return value;

        if (alias is not null && (alias.Equals("Byte[]", StringComparison.OrdinalIgnoreCase) ||
                                  alias.EndsWith("Stream", StringComparison.OrdinalIgnoreCase)))
            return Outside($"is binary content ('{alias}'), which Elsa 3 sent as application/octet-stream; Elsa 4 sends text or JSON only",
                "In Elsa 3, make the expression return text, or a value that is sent as JSON (an object, a list, a number), and run the migration again.");

        var contentType = context.Activity.AdditionalProperties
            .FirstOrDefault(property => property.Key.Equals("contentType", StringComparison.OrdinalIgnoreCase)).Value;
        if (!Elsa3TypedValues.IsBound(contentType) || IsBlankExpression(contentType))
            return value;
        if (Elsa3TypedValues.TryGetLiteral(contentType, out var mediaType))
        {
            if (mediaType is "application/json" or "text/json")
                return value;
            if (IsJsonMediaType(mediaType))
            {
                // Elsa 3 matched its JSON writer by exact string, so it sent the value's type name; Elsa 4 sends the JSON.
                Warn(context, HttpResponseJsonVariant, propertyName);
                return value;
            }
            // The content type is input text, so the refusal names the cause without it (spec 1237 FR-019).
            return Outside($"is given by an expression whose declared type is '{alias}', and ContentType is a fixed type other than JSON. Elsa 3 then sent the name of the value's .NET type as the body, not the value itself",
                "In Elsa 3, make the expression return the text to send and set the input's type to String, or set ContentType to application/json so that the value is sent as JSON, and run the migration again.");
        }
        return Outside($"is given by an expression whose declared type is '{alias}', and an expression gives ContentType as well. Elsa 3 sent the value as JSON only when ContentType came out as exactly application/json or text/json, which the conversion cannot know",
            "In Elsa 3, set ContentType to the fixed text application/json, or make this expression return text and set the input's type to String, and run the migration again.");

        JsonElement? Outside(string reason, string guidance)
        {
            context.Error(ValueOutsideContract, $"Input '{propertyName}' {reason}.", guidance, propertyName);
            return null;
        }
    }

    /// <summary>A JSON media type, ignoring letter case and parameters: <c>application/json</c>, <c>text/json</c> or a <c>+json</c> type.</summary>
    private static bool IsJsonMediaType(string? mediaType)
    {
        var type = mediaType?.Split(';', 2)[0].Trim() ?? string.Empty;
        return type.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
               type.Equals("text/json", StringComparison.OrdinalIgnoreCase) ||
               type.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether the property is bound to a non-literal expression whose script is blank (Elsa 3 evaluates it to null).</summary>
    private static bool IsBlankExpression(JsonElement value) =>
        Elsa3TypedValues.IsExpression(value) &&
        Elsa3TypedValues.TryGetExpression(value, out _, out var script) &&
        script.ValueKind == JsonValueKind.String &&
        string.IsNullOrWhiteSpace(script.GetString());

    private static bool IsJson(string? literal)
    {
        if (string.IsNullOrWhiteSpace(literal))
            return true;
        try
        {
            using var _ = JsonDocument.Parse(literal);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Elsa 3 writes <c>{}</c> on save and sends no extra headers; Elsa 4 sends none when <c>Headers</c> is unbound, and
    /// cannot read the text <c>{}</c> as its header dictionary. A literal map is bound as an object, which publication
    /// reads into the dictionary, and so is a static Object expression map. Any other expression is carried as it is: Elsa 4
    /// reads a single string or an array per header at run time, as Elsa 3 did (#5803).
    /// </summary>
    private static JsonElement? CheckHttpHeaderMap(Elsa3RewriteContext context, string propertyName, JsonElement value)
    {
        var request = StringComparer.OrdinalIgnoreCase.Equals(propertyName, "requestHeaders");
        // An Object expression is a static JSON map, read like a literal one.
        if (!Elsa3TypedValues.TryGetLiteral(value, out var literal) && !TryGetObjectExpression(value, out literal))
            return request ? CheckRequestHeaderExpression(context, propertyName, value) : value;
        if (Elsa3TypedValues.IsEmptyLiteral(literal))
            return null;
        // Spec 1250: a request header with one value stays one string, which Elsa 4 reads as one value; several stay an array.
        if (TryMultiValueHeaders(literal, out var headers, singleAsString: request))
            return Elsa3TypedValues.CreateExpression("Object", "Object", headers);

        context.Error(ValueOutsideContract,
            $"Input '{propertyName}' is not a set of headers the conversion can read. It must be a JSON object with one entry for each header: the header's name, with one value or a list of values.",
            "In Elsa 3, write the headers as a JSON object, such as {\"X-Acme-Key\": \"abc\"} or {\"Accept\": [\"application/json\", \"text/plain\"]}, with each header name once, and run the migration again.",
            propertyName);
        return null;
    }

    /// <summary>
    /// Spec 1250 FR-003: Elsa 3 converted a request-header expression's value to <c>HttpHeaders</c>, and a string value
    /// that held a JSON map was read as that map. Elsa 4 reads a map only, so a JavaScript map is carried as a script that
    /// parses a string result, and a Liquid template (always text) is refused. Any other expression is carried.
    /// </summary>
    private static JsonElement? CheckRequestHeaderExpression(Elsa3RewriteContext context, string propertyName, JsonElement value)
    {
        if (!Elsa3TypedValues.TryGetExpression(value, out var syntax, out var expression))
            return value;
        if (string.Equals(syntax, "Liquid", StringComparison.OrdinalIgnoreCase))
        {
            context.Error(ValueOutsideContract,
                $"Input '{propertyName}' is a Liquid template, which renders text; Elsa 3 read a JSON map from that text, and Elsa 4 reads a header map only.",
                "Compute the headers in a JavaScript expression that returns an object, such as return { 'X-Header': getVariable('Value') };, before converting.",
                propertyName);
            return null;
        }

        if (!string.Equals(syntax, "JavaScript", StringComparison.OrdinalIgnoreCase) || expression.ValueKind != JsonValueKind.String)
            return value;
        if (!Elsa3JavaScriptBodies.TryReturningBody(expression.GetString() ?? string.Empty, out var body, out var reason))
        {
            context.Error(ValueOutsideContract,
                $"Input '{propertyName}' is a JavaScript expression that {reason}, so its header map cannot be read as Elsa 3 read it.",
                "End the script with the header map, or a return statement, before converting.",
                propertyName);
            return null;
        }

        return Elsa3TypedValues.CreateExpression(Elsa3TypedValues.TypeAlias(value) ?? "HttpHeaders", "JavaScript", HeaderMapScript(body!));
    }

    /// <summary>
    /// A header-map script whose string result is parsed as JSON, as Elsa 3 converted text to <c>HttpHeaders</c>; a blank
    /// string is no headers, as Elsa 3 converted it to null.
    /// </summary>
    internal static string HeaderMapScript(string body) =>
        "(() => {\n  const $elsa3HeaderMap = (() => {\n" + body + "\n  })();\n" +
        "  return typeof $elsa3HeaderMap === 'string' ? ($elsa3HeaderMap.trim() === '' ? {} : JSON.parse($elsa3HeaderMap)) : $elsa3HeaderMap;\n})()";

    internal static bool TryGetObjectExpression(JsonElement value, out string? json)
    {
        json = null;
        if (!Elsa3TypedValues.TryGetExpression(value, out var type, out var expressionValue) ||
            !string.Equals(type, "Object", StringComparison.OrdinalIgnoreCase))
            return false;
        json = expressionValue.ValueKind == JsonValueKind.String ? expressionValue.GetString() : expressionValue.GetRawText();
        return true;
    }

    private static bool TryMultiValueHeaders(string? literal, out string headers, bool singleAsString = false)
    {
        headers = "{}";
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(literal!);
        }
        catch (JsonException)
        {
            return false;
        }

        if (node is not JsonObject map)
            return false;
        var multi = new JsonObject();
        KeyValuePair<string, JsonNode?>[] entries;
        try
        {
            entries = map.ToArray();
        }
        catch (ArgumentException)
        {
            // A header name written twice: a JsonObject throws when it reads the duplicate. Elsa 3 faulted on it too.
            return false;
        }

        foreach (var (name, header) in entries)
        {
            switch (header)
            {
                case JsonValue scalar:
                    multi[name] = singleAsString ? JsonValue.Create(scalar.ToString()) : new JsonArray(scalar.ToString());
                    break;
                case JsonArray { Count: 1 } one when singleAsString && one[0] is JsonValue only:
                    multi[name] = JsonValue.Create(only.ToString());
                    break;
                case JsonArray array when array.All(item => item is JsonValue):
                    multi[name] = new JsonArray(array.Select(item => (JsonNode?)JsonValue.Create(item!.ToString())).ToArray());
                    break;
                default:
                    return false;
            }
        }

        headers = multi.ToJsonString();
        return true;
    }

    /// <summary>
    /// A container's own variables (Sequence, Flowchart) go into its native structure, scoped to the container (R7).
    /// </summary>
    private void ReadContainerVariables(Elsa3RewriteContext context, bool unresolved = false)
    {
        if (!unresolved && context.Node.Resolved?.Entry?.FindMember("Variables") is not { Rule: Elsa3MemberRuleKind.Structure } ||
            !context.TryGetProperty("Variables", out var property, out var variables) ||
            variables.ValueKind != JsonValueKind.Array)
            return;

        try
        {
            foreach (var item in variables.EnumerateArray())
            {
                var variable = item.Deserialize<Elsa3Variable>(Elsa3JsonOptions);
                if (variable is null || string.IsNullOrWhiteSpace(variable.Id))
                    continue;
                if (Elsa3VariableMapper.DescribeUnregisteredType(wellKnownTypeRegistry, variable) is { } notice)
                    context.Info(Elsa3ImportDiagnosticCodes.VariableTypeUnregistered, notice.Message, notice.Guidance, property, metadata: notice.Metadata);
                if (Elsa3StorageDriverCorrections.Describe("Variable", variable.Name, variable.StorageDriverTypeName) is { } correction)
                    context.Warning(correction.Code, correction.Message, correction.Guidance, property, metadata: correction.Metadata);
                if (TryMapVariable(context.Plan, variable, $"{context.Node.JsonPath}{Elsa3ConversionDiagnostics.FormatProperty(property)}.value", out var mapped, out var refusal))
                    context.Node.Variables.Add(mapped);
                else
                    context.Error(refusal!.Code, refusal.Message, refusal.Guidance, property);
            }
        }
        catch (JsonException exception)
        {
            context.Error(UnknownMember, $"The variables of this activity could not be read: their JSON is not what Elsa 3 writes for a variable ({exception.GetType().Name}).", "In the Elsa 3 definition's JSON, check the 'variables' list of this activity. Each variable is an object such as {\"id\": \"a1\", \"name\": \"AcmeTotal\", \"typeName\": \"Int32\", \"value\": \"0\"}. When the file was changed by hand, export the workflow from Elsa 3 again. Then run the migration again.", property);
        }
    }

    private static void RemoveConsumedStructure(Elsa3RewriteContext context)
    {
        var entry = context.Node.Resolved!.Entry;
        if (entry is null)
            return;
        foreach (var rule in entry.Members.Where(rule => rule.Rule == Elsa3MemberRuleKind.Structure))
        {
            var names = context.Activity.AdditionalProperties.Keys
                .Where(name => StringComparer.OrdinalIgnoreCase.Equals(name, rule.Elsa3Name) && !context.Node.RewrittenProperties.Contains(name))
                .ToArray();
            foreach (var name in names)
                context.Activity.AdditionalProperties.Remove(name);
        }
    }

    private void PinIntrinsic(Elsa3RewriteContext context)
    {
        var node = context.Node;
        if (node.Resolved?.IntrinsicKind is not { } kind || node.Intrinsic is not null)
            return;

        switch (kind)
        {
            case AuthoredWorkflowIntrinsicKind.SetCorrelationId:
            case AuthoredWorkflowIntrinsicKind.SetInstanceName:
                node.Intrinsic = new AuthoredWorkflowIntrinsic(kind, new TypeReference("String"));
                break;
            case AuthoredWorkflowIntrinsicKind.SetOutput:
                node.Intrinsic = new AuthoredWorkflowIntrinsic(kind, OutputType(context));
                break;
            case AuthoredWorkflowIntrinsicKind.Finish:
                node.Intrinsic = new AuthoredWorkflowIntrinsic(kind);
                break;
            case AuthoredWorkflowIntrinsicKind.Set:
                if (!node.Failed)
                    context.Error(UnsupportedMode,
                        "This Set Variable names no variable, so its value has no place to go.",
                        "In Elsa 3, select the variable this Set Variable sets, or remove the activity, and run the migration again.",
                        "variable");
                break;
        }
    }

    private TypeReference OutputType(Elsa3RewriteContext context)
    {
        if (context.Activity.AdditionalProperties.TryGetValue(Elsa3IntrinsicContracts.NameKey, out var name) &&
            Elsa3TypedValues.TryGetLiteral(name, out var outputName) &&
            context.Plan.Definition.Outputs?.FirstOrDefault(output => StringComparer.OrdinalIgnoreCase.Equals(output.Name, outputName)) is { } declared &&
            !string.IsNullOrWhiteSpace(declared.Type))
            return ResolveType(declared.Type);
        return new TypeReference(TypeAliasConvention.AnyAlias);
    }

    private static void CheckRequiredInputs(Elsa3RewriteContext context)
    {
        var node = context.Node;
        if (node.Failed || node.Resolved is null)
            return;
        foreach (var input in node.Resolved.Inputs.Where(input => input.IsRequired))
        {
            if (context.Activity.AdditionalProperties.TryGetValue(input.ReferenceKey, out var value) &&
                (Elsa3TypedValues.IsBound(value) || IsEmittedDefault(node, input.ReferenceKey, value) ||
                 input.ReferenceKey == Elsa3IntrinsicContracts.ValueKey &&
                 node.Intrinsic?.Kind is AuthoredWorkflowIntrinsicKind.Set or AuthoredWorkflowIntrinsicKind.SetOutput &&
                 Elsa3TypedValues.IsNullLiteral(value)))
                continue;
            context.Error(RequiredInputUnbound,
                $"Elsa 4 activity '{node.Resolved.ActivityTypeKey ?? node.Resolved.ActivityVersionId}' needs a value for its input '{input.ReferenceKey}', and this Elsa 3 activity gives it none.",
                $"In Elsa 3, give this activity the value that input '{input.ReferenceKey}' needs, and run the migration again.",
                input.ReferenceKey);
        }
    }

    /// <summary>
    /// Whether the value is the literal the entry's R2 rule, or a null member's recorded conversion (spec 267), emits for
    /// the member. A blank value (WriteLine's empty line, a cleared correlation id) is bound although
    /// <see cref="Elsa3TypedValues.IsBound"/> counts a blank literal as unbound. A null conversion counts only where the
    /// member pass wrote it: an Elsa 3 blank literal is not null, and keeps its own rule (#3281).
    /// </summary>
    private static bool IsEmittedDefault(Elsa3NodePlan node, string elsa4Key, JsonElement value)
    {
        var rule = node.Resolved?.Entry?.Members.FirstOrDefault(member => member.Kind == Elsa3MemberKind.Input &&
                                                                          StringComparer.Ordinal.Equals(member.Elsa4Key, elsa4Key));
        var emitted = rule switch
        {
            _ when node.NullEmits.TryGetValue(elsa4Key, out var corrected) => corrected,
            { Rule: Elsa3MemberRuleKind.DefaultFlip, Elsa3Default: { ValueKind: JsonValueKind.String } elsa3Default } => elsa3Default.GetString(),
            _ => null
        };
        return emitted is not null &&
               Elsa3TypedValues.TryGetLiteral(value, out var literal) &&
               StringComparer.Ordinal.Equals(literal, emitted);
    }

    /// <summary>
    /// Moves the activities an unresolved node's properties embed (an Elsa 3 port, or a list of cases holding one) into
    /// its <c>activities</c>, each with its original JSON path, so the scan visits them. Without the node's contract the
    /// ports are unknown, so an embedded activity is recognised by its shape: an object with a string <c>type</c>,
    /// <c>id</c> and <c>nodeId</c> and a numeric <c>version</c>, outside any typed value. A property that embeds one is taken off the node, so its references are not read twice.
    /// </summary>
    private void LiftEmbeddedChildren(Elsa3ConversionPlan plan, Elsa3NodePlan nodePlan, Dictionary<Elsa3Activity, string> childPaths)
    {
        var node = nodePlan.Node;
        foreach (var (propertyName, value) in node.AdditionalProperties.ToArray())
        {
            var found = new List<(JsonElement Json, string Path)>();
            FindEmbedded(value, $"{nodePlan.JsonPath}.{propertyName}", found);
            if (found.Count == 0)
                continue;

            node.AdditionalProperties.Remove(propertyName);
            node.Activities ??= [];
            foreach (var (json, path) in found)
                if (ReadChild(plan, nodePlan, json, path, childPaths) is { } child)
                    node.Activities.Add(child);
        }

        static void FindEmbedded(JsonElement value, string path, List<(JsonElement Json, string Path)> found)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object when IsActivity(value):
                    found.Add((value, path));
                    break;
                // A typed value (a literal, an expression or a memory reference) holds data, never a child activity.
                case JsonValueKind.Object when value.TryGetProperty("expression", out _) || value.TryGetProperty("memoryReference", out _):
                    break;
                case JsonValueKind.Object:
                    foreach (var property in value.EnumerateObject())
                        FindEmbedded(property.Value, $"{path}.{property.Name}", found);
                    break;
                case JsonValueKind.Array:
                    var index = 0;
                    foreach (var item in value.EnumerateArray())
                        FindEmbedded(item, $"{path}[{index++}]", found);
                    break;
            }
        }

        // Elsa 3 writes a string type, id and nodeId and a numeric version on every serialized activity.
        static bool IsActivity(JsonElement value) =>
            value.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
            value.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String &&
            value.TryGetProperty("nodeId", out var nodeId) && nodeId.ValueKind == JsonValueKind.String &&
            value.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number;
    }

    private Elsa3Activity? ReadChild(
        Elsa3ConversionPlan plan,
        Elsa3NodePlan parent,
        JsonElement json,
        string jsonPath,
        Dictionary<Elsa3Activity, string> childPaths)
    {
        try
        {
            var child = json.Deserialize<Elsa3Activity>(Elsa3JsonOptions);
            if (child is null)
                return null;
            child.AdditionalProperties ??= new Dictionary<string, JsonElement>();
            childPaths[child] = jsonPath;
            return child;
        }
        catch (JsonException exception)
        {
            plan.Diagnostics.Add(Elsa3ConversionDiagnostics.Error(plan, parent, UnknownMember,
                $"A child activity at '{jsonPath}' could not be read as an Elsa 3 activity ({exception.GetType().Name}).",
                "In the Elsa 3 definition's JSON, look at the activity at that path: it must be a JSON object as Elsa 3 writes an activity, with a 'type', an 'id' and its properties. When the file was changed by hand, export the workflow from Elsa 3 again. Then run the migration again."));
            parent.Failed = true;
            return null;
        }
    }

    private TypeReference ResolveType(string elsa3TypeToken) =>
        TypeReferenceFactory.FromClrType(
            LegacyClrTypeResolver.Resolve(wellKnownTypeRegistry, elsa3TypeToken),
            wellKnownTypeRegistry.GetAliasOrDefault);

    private static void Warn(Elsa3RewriteContext context, string code, string? property) =>
        context.Warning(code, WarningMessages.GetValueOrDefault(code, code),
            WarningGuidance.GetValueOrDefault(code, "Review the converted workflow's behaviour for this difference."), property);

    private static readonly IReadOnlyDictionary<string, string> WarningGuidance = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [HttpOutcomeSingle] = "No action is needed when the workflow should go on only after a 2xx answer. To go on after every answer, as Elsa 3 did: in Elsa 3, replace this activity with Flow Send HTTP Request, " +
            "with the same inputs and captures and one expected status code (200, for example), keep the connection from Done, and run the migration again; the Done connection then converts to a connection from every answer, matched or not. " +
            "Before: Send HTTP Request 'AcmeSendOrder' with Done connected to 'AcmeLogAnswer'. After: Flow Send HTTP Request 'AcmeSendOrder' with expected status code 200 and Done connected to 'AcmeLogAnswer'. " +
            "Check: in Elsa 3 the Done connection also ran after a connection failure and after a time-out; to keep that, connect 'Failed to connect' and 'Timeout' to the same activity as well.",
        [LogDestination] = "In the Elsa 4 host's logging configuration, send this step's category ('Process' when the step sets none) to the destinations the Elsa 3 default sinks wrote to, with the same minimum level. " +
            "Before: Elsa 3 LoggingFramework with default sink 'AcmeFile' at minimum level Information. After: the Elsa 4 host's logging writes category 'Process' at Information and above to the same file. " +
            "Check: log queries and dashboards that filter on WorkflowDefinitionId, WorkflowDefinitionVersionId or WorkflowDefinitionVersion. When one is needed, add it in Elsa 3 to the step's Attributes as a literal " +
            "(for example WorkflowDefinitionId with the definition's id) and run the migration again: Elsa 3 writes its own value over it, so nothing changes there, and Elsa 4 writes the literal. " +
            "Check also: an entry Elsa 3 had queued was lost when the host stopped; Elsa 4 can write an entry twice when the step runs again after a crash.",
        [LogArgumentsByName] = "No action is needed for the workflow. Check: log searches and alerts that match the text Elsa 3 wrote. " +
            "Before (Elsa 3): message 'Acme order {OrderId}' with arguments { OrderId: 42 } wrote 'Acme order [OrderId, 42]'. After (Elsa 4): 'Acme order 42'. " +
            "Two more cases differ: a single number or Boolean a script returns filled nothing in Elsa 3 (the message was written as it is) and fills the first placeholder in Elsa 4; " +
            "a list written as literal text was one value in Elsa 3 and fills the placeholders by position in Elsa 4. A list an expression returns fills them by position in both.",
        [WaitedChildCancelledWithParent] = "No action is needed when the child's work is of no use once its caller is cancelled; that is the usual case. " +
            "When the child must finish whatever happens to its caller (it sends a confirmation or books a payment, for example), start it without waiting: " +
            "in Elsa 3, turn Wait for completion off on a Dispatch Workflow or a Bulk Dispatch Workflows, or replace an Execute Workflow with a Dispatch Workflow with Wait for completion off, and run the migration again. " +
            "Example: 'AcmeOrderIntake' starts 'AcmeSendConfirmation' without waiting; cancelling the intake then leaves the confirmation running. " +
            "Check: a caller that does not wait cannot read the child's result. A caller that needs the result has to wait, and its child is cancelled with it.",
        [BulkDispatchCapped] = "No action is needed for 1,000 items or fewer; a long list takes longer than in Elsa 3, because 16 items run at a time. " +
            "For more than 1,000 items, split the list into batches in Elsa 3 and run the migration again: a ForEach over the batches, with one bulk dispatch per batch. Example: 2,500 acme orders become three batches of at most 1,000.",
        [ForZeroStepFaults] = "Give Step a number other than 0. When an expression gives the step, make sure it cannot give 0. " +
            "Example: Step is 'getAcmeBatchSize()', which is 0 for an empty order: in Elsa 4 the For fails there, and the workflow's incident handling decides what follows.",
        [BreakStopsAtParallel] = "No action is needed when the Break is meant to end only its own branch. To leave the loop around the Fork: in Elsa 3, set a variable in the branch instead of the Break (for example 'AcmeStop' to true), " +
            "put an If on that variable after the Fork with the Break inside it, and run the migration again.",
        [HttpResponseJsonVariant] = "No action is needed when the receiver expects JSON. " +
            "Example: content type 'application/problem+json' with an object. Elsa 3 sent a type name such as 'System.Dynamic.ExpandoObject'; Elsa 4 sends '{\"title\":\"Order not found\"}'. " +
            "Check a receiver that was built around the Elsa 3 answer.",
    };

    private static void Error(Elsa3ConversionPlan plan, Elsa3NodePlan node, string code, string message, string guidance,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        node.Failed = true;
        plan.Diagnostics.Add(Elsa3ConversionDiagnostics.Error(plan, node, code, message, guidance, extra: metadata));
    }

    internal const string ExecuteWorkflowDurableMessage =
        "Elsa 3 ran the child workflow at once, in the same call that was running the calling workflow. Elsa 4 starts the child as a separate run and waits until it has finished. " +
        "This matters when an HTTP request started the caller: in Elsa 3 the child ran inside that request, and in Elsa 4 it does not. The child cannot read that request, and a Write HTTP Response in the child does not answer it.";

    /// <summary>What to do about <see cref="ExecuteWorkflowDurableMessage"/>.</summary>
    internal const string ExecuteWorkflowDurableGuidance =
        "No action is needed when the child only receives inputs and returns outputs. Check two things. " +
        "First, only when an HTTP request starts the caller: when the child reads the request or writes the response, move that to the caller in Elsa 3 and run the migration again. Pass what the child needs as inputs, and return what it produces as outputs. " +
        "Example: 'AcmeOrderIntake' starts on an HTTP request and executes 'AcmeCreditCheck', which wrote the HTTP response itself. After: 'AcmeCreditCheck' returns the output 'Decision', and 'AcmeOrderIntake' writes the response with it. " +
        "Second, waiting: the caller now waits for as long as the child runs, also when the child pauses on a Delay or an Event. " +
        "When the caller must go on without the child's result, replace the Execute Workflow in Elsa 3 with a Dispatch Workflow with Wait for completion off, and run the migration again.";

    private static readonly IReadOnlyDictionary<string, string> WarningMessages = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [HttpOutcomeSingle] = "Elsa 3 completed this request with Done whatever the response status, so its Done connection always ran; Elsa 4 selects Done for a 2xx response and Failed (or Timeout) otherwise.",
        [ForZeroStepFaults] = "When Step is 0, Elsa 4 fails this For. Elsa 3 repeated the first pass for ever, because the counter never moved.",
        [BreakStopsAtParallel] = "This Break is inside a branch of a Fork (a Parallel in Elsa 4). In Elsa 4 it ends that branch only: the other branches keep running, and a loop around the Fork goes on with its next pass. Elsa 3 ended the whole Fork and left the loop.",
        [ExecuteWorkflowDurable] = ExecuteWorkflowDurableMessage,
        [WaitedChildCancelledWithParent] = "This activity starts a child workflow and waits for it (or may wait, when Wait for completion is an expression). When the waiting workflow is cancelled, Elsa 4 cancels the child as well; Elsa 3 left the child running. " +
            "Example: 'AcmeOrderIntake' waits for 'AcmeCreditCheck'. Someone cancels the intake: in Elsa 4 the credit check stops too.",
        [OutcomeUndeclared] = "The reusable workflow completes with an outcome its definition does not declare; it is declared in the converted contract.",
        [OutcomeUnreached] = "The reusable workflow declares an outcome that nothing completes with; it is left out of the converted contract.",
        [BulkDispatchCapped] = "Elsa 4 limits a bulk dispatch. It fails when Items holds more than 1,000 items, and it works on at most 16 items at the same time, starting the next when one is done. " +
            "(An item is done when its child has ended and its branch has run or, when the activity does not wait, when its child has been started.) Elsa 3 started a child for every item at once, with no limit.",
        [LogDestination] = "Elsa 3 queued this entry and a background worker wrote it to the host's default log sinks, with the workflow definition's id, version id and version and the workflow instance id; " +
            "Elsa 4 writes it during the step to the host's own logging under the step's category, with the workflow instance id only.",
        [LogArgumentsByName] = "Elsa 3 filled the message's placeholders by position, and wrote each member of an object as a name and value pair; Elsa 4 fills an object's values by placeholder name.",
        [HttpResponseJsonVariant] = "The content is an object, and the content type is a JSON type written another way than 'application/json' (for example 'application/problem+json' or 'application/json; charset=utf-8'). " +
            "Elsa 3 knew only the exact texts 'application/json' and 'text/json', so here it sent the object's .NET type name as text; Elsa 4 sends the object as JSON.",
    };
}
