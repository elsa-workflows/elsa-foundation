using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Resolution;
using Elsa3.Models;

namespace Elsa3.Mapping.ActivityMap.Rewrites;

/// <summary>
/// HttpEndpoint request projections (plan D-11 to D-13, D-17). Elsa 3 exposes the request headers and query string as
/// separate outputs whose values are a string, or an array when the key repeats. Elsa 4 has one <c>Request</c> output
/// whose headers and query map each key to a list, and a binding cannot project part of an output. For each captured
/// <c>Headers</c>/<c>QueryStringData</c>, the rewrite inserts a <c>set</c> node right after the endpoint that rebuilds
/// the Elsa 3 shape from <c>Request</c> into the variable Elsa 3 captured into: that workflow variable when it is one,
/// else a synthesized workflow variable the captured memory slot is aliased to. (<c>ResponseMode = Sync</c> is a
/// synthetic member default of the map entry.)
/// </summary>
internal sealed class Elsa3HttpTriggerResponseModeRewrite : IElsa3NodeRewrite
{
    private const string RequestOutput = "Request";

    private static readonly (string Member, string Suffix, string RequestProperty)[] Projections =
    [
        ("Headers", "headers", "headers"),
        ("QueryStringData", "query", "query"),
    ];

    public Elsa3NodeRewriteKind Kind => Elsa3NodeRewriteKind.HttpTriggerResponseMode;

    /// <summary>Elsa 4's default inline bound for an upload: the HTTP endpoint's default maximum request body.</summary>
    internal const long InlineUploadBytes = 1024 * 1024;

    public ValueTask ApplyAsync(Elsa3RewriteContext context, CancellationToken cancellationToken)
    {
        WarnUploadAboveInline(context);
        foreach (var (member, suffix, requestProperty) in Projections)
        {
            if (!context.TryGetProperty(member, out var property, out var value) || !Elsa3TypedValues.IsCaptured(value))
                continue;

            var memoryId = value.GetProperty("memoryReference").GetProperty("id").GetString()!;
            if (Target(context, memoryId, suffix, property) is { } variableKey)
                Insert(context, suffix, requestProperty, variableKey, property);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Spec 1247 D7: an endpoint that takes files (it captures Files or File, or sets a file limit) keeps its size limits
    /// as authored, never lowered. A limit above Elsa 4's default inline bound means uploads that large become workflow
    /// state, so the converter says so.
    /// </summary>
    private static void WarnUploadAboveInline(Elsa3RewriteContext context)
    {
        var takesFiles = new[] { "Files", "File" }.Any(output => context.TryGetProperty(output, out _, out var value) && Elsa3TypedValues.IsCaptured(value)) ||
                         new[] { "FileSizeLimit", "AllowedFileExtensions", "BlockedFileExtensions", "AllowedMimeTypes" }
                             .Any(input => context.TryGetProperty(input, out _, out var value) && Elsa3TypedValues.IsBound(value));
        if (!takesFiles)
            return;

        var request = Limit(context, "RequestSizeLimit", out var requestProperty);
        var file = Limit(context, "FileSizeLimit", out var fileProperty);
        string Bytes(long value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (request is { } requestBytes && requestBytes > InlineUploadBytes)
            context.Warning(Elsa3ActivityDiagnosticCodes.UploadAboveInline,
                $"RequestSizeLimit is {Bytes(requestBytes)} bytes, above the 1 MiB Elsa 4 holds an upload inline by default. The limit is kept, so uploads that large become that much workflow state.",
                "Lower the limit in the Elsa 3 workflow if uploads can be smaller, or accept the larger workflow state until Elsa 4 stores files outside it.",
                requestProperty);

        // A file limit above what the request may carry: Elsa 4 bounds every request by RequestSizeLimit, or the host's
        // default of 1 MiB without one, so files that large are refused with 413 (D7: said, never silently lowered).
        var requestBound = request ?? InlineUploadBytes;
        if (file is { } fileBytes && fileBytes > requestBound)
            context.Warning(Elsa3ActivityDiagnosticCodes.UploadAboveInline,
                request is null
                    ? $"FileSizeLimit is {Bytes(fileBytes)} bytes, but without a RequestSizeLimit Elsa 4 refuses a request over the host's default of 1 MiB (413), so files that large cannot arrive."
                    : $"FileSizeLimit is {Bytes(fileBytes)} bytes, above RequestSizeLimit ({Bytes(requestBound)} bytes): Elsa 4 refuses a larger request (413), so files that large cannot arrive.",
                "In the Elsa 3 workflow, set RequestSizeLimit to at least the largest upload you accept (uploads above 1 MiB become that much workflow state), or lower FileSizeLimit.",
                fileProperty);
    }

    private static long? Limit(Elsa3RewriteContext context, string name, out string property)
    {
        if (context.TryGetProperty(name, out property, out var value) && Elsa3TypedValues.TryGetLiteral(value, out var literal) &&
            long.TryParse(literal, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var bytes))
            return bytes;
        return null;
    }

    /// <summary>The workflow variable the set node writes, or null when the capture cannot be expressed (reported).</summary>
    private static string? Target(Elsa3RewriteContext context, string memoryId, string suffix, string property)
    {
        var definition = context.Plan.Definition;
        if (definition.Variables.Any(variable => StringComparer.Ordinal.Equals(variable.Id, memoryId)))
            return memoryId;

        if (context.Ancestors().Any(ancestor => ancestor.Variables.Any(variable => StringComparer.Ordinal.Equals(variable.Definition.ReferenceKey, memoryId))))
        {
            context.Error(Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
                $"Output '{property}' is captured into variable '{memoryId}', which is declared on a container activity (such as a Sequence or a Flowchart) and not on the workflow. The conversion rebuilds this output with an extra step after the endpoint, and that step can write only to a variable of the workflow itself.",
                $"In Elsa 3, declare the variable on the workflow instead of on the container, capture '{property}' into it, and run the migration again.",
                property);
            return null;
        }

        // A bare memory slot: a synthesized workflow variable stands in for it (D-13).
        var synthesized = $"http.{Elsa3ConversionDiagnostics.NodeId(context.Activity)}.{suffix}";
        if (!definition.Variables.Any(variable => StringComparer.Ordinal.Equals(variable.Id, synthesized)))
            definition.Variables.Add(new Elsa3Variable { Id = synthesized, Name = synthesized, TypeName = "Object" });
        context.Plan.MemoryAliases[memoryId] = synthesized;
        return synthesized;
    }

    private static void Insert(Elsa3RewriteContext context, string suffix, string requestProperty, string variableKey, string property)
    {
        var endpoint = context.Activity;
        var parent = context.Node.Parent;
        var parentPlan = parent is null ? null : context.Plan.Find(parent);
        if (parentPlan is { Resolved: null })
            return; // the container itself is unconvertible and already reported

        var slotIndex = parentPlan?.Slots.FindIndex(slot => ReferenceEquals(slot.Child, endpoint)) ?? -1;
        var slotName = slotIndex < 0 ? null : parentPlan!.Slots[slotIndex].SlotName;
        var slot = parentPlan?.Resolved?.Structure?.Payload.Slots.FirstOrDefault(candidate => StringComparer.Ordinal.Equals(candidate.Name, slotName));
        if (slot is null || slot.CollectionProperty is not null || !string.Equals(slot.Cardinality, "Many", StringComparison.OrdinalIgnoreCase))
        {
            context.Error(Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
                $"Output '{property}' is captured. Elsa 4 has no separate output for it, so the conversion adds a step right after the endpoint that rebuilds the value from the request. Here the endpoint is not in a list of activities (it is, for example, the whole workflow or the single body of a loop), so there is no place for that step.",
                "In Elsa 3, put the endpoint in a Sequence and run the migration again. Before: the body of the workflow is the HTTP Endpoint. After: the body is a Sequence whose first activity is the HTTP Endpoint.",
                property);
            return;
        }

        var nodeId = $"{Elsa3ConversionDiagnostics.NodeId(endpoint)}.http-{suffix}";
        var source =
            // No computed member access by name: the read-only analysis treats values[key] as possible state access.
            "(function (values) { return Object.fromEntries(Object.entries(values).map(function (pair) { var list = pair[1]; " +
            "return [pair[0], list.length === 0 ? null : list.length === 1 ? list[0] : list]; })); })" +
            // The request reaches the script as JSON; read either casing of the property so neither serializer
            // convention yields a silently empty value.
            $"(args.request.{requestProperty} || args.request.{char.ToUpperInvariant(requestProperty[0])}{requestProperty[1..]} || {{}})";
        var expression = new ExpressionDefinition(
            "JavaScript",
            source,
            new TypeReference(TypeAliasConvention.AnyAlias),
            new Dictionary<string, ExpressionParameterBinding>(StringComparer.Ordinal)
            {
                ["request"] = new ActivityResultExpressionParameterBinding(Elsa3ConversionDiagnostics.NodeId(endpoint), RequestOutput)
            },
            JsonSerializer.SerializeToElement(new { }, JsonBaseline.Options),
            ExpressionCapabilityProfiles.BindingReadonlyV1);
        var setNode = new Elsa3Activity
        {
            Id = nodeId,
            NodeId = nodeId,
            Name = nodeId,
            Type = "Elsa.SetVariable",
            AdditionalProperties = new Dictionary<string, JsonElement>
            {
                [Elsa3IntrinsicContracts.ValueKey] = JsonSerializer.SerializeToElement(new
                {
                    typeName = "Object",
                    expression = new { type = "JavaScript", value = expression }
                }, JsonBaseline.Options)
            }
        };

        var setPlan = new Elsa3NodePlan(setNode, $"{context.Node.JsonPath}{Elsa3ConversionDiagnostics.FormatProperty(property)}", parent)
        {
            Resolved = Elsa3IntrinsicContracts.Resolve(Elsa3IntrinsicContracts.Set, null),
            SynthesizedFrom = (endpoint, suffix == "query" ? "QueryStringData" : "Headers"),
            Intrinsic = new AuthoredWorkflowIntrinsic(
                AuthoredWorkflowIntrinsicKind.Set,
                new TypeReference(TypeAliasConvention.AnyAlias),
                new VariableReference(variableKey, VariableReference.WorkflowScopeId))
        };
        context.Plan.Nodes[setNode] = setPlan;

        var siblings = parent!.Activities!;
        siblings.Insert(siblings.IndexOf(endpoint) + 1, setNode);
        parentPlan!.Slots.Insert(slotIndex + 1, new Elsa3SlotChild(slotName!, null, setNode));
        // In a list the position orders it; in a flowchart graph conversion connects it after the endpoint (spec 239 R-10).
        if (Elsa3FlowchartGraphBuilder.IsFlowchart(parentPlan))
            context.Node.FollowedBy.Insert(0, setNode);
    }
}
