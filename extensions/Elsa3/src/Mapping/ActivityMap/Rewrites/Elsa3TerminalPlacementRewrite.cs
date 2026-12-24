using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Resolution;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.ActivityMap.Rewrites;

/// <summary>
/// Complete and End. In a plain workflow a Complete with at most one literal outcome becomes the <c>finish</c>
/// intrinsic wherever it sits, and so does an End in the workflow's root flowchart (it finishes with <c>Done</c>).
/// Reusable workflows emit the graph <c>Complete</c> activity instead (plan D-1 to D-4), handled by
/// <see cref="ApplyReusableAsync"/>, with one literal outcome or several (spec 1208 FR-029).
/// </summary>
/// <remarks>
/// Elsa 3.6.3: Complete sends <c>CompleteCompositeSignal</c> up its ancestors. Only a composite handles it and stops it:
/// the workflow itself, or a reusable workflow used as an activity. Flowchart, Sequence, If and Switch pass it on, and a
/// loop completes itself and passes it on. So a Complete at any depth ends the nearest composite and cancels what still
/// runs inside it: in a plain workflow that is the whole workflow, which is what Elsa 4 <c>finish</c> does; in a reusable
/// one it is the activity, with its outcomes, which is what the graph <c>Complete</c> does. End is different: it ends
/// only the flowchart it sits in.
/// </remarks>
internal sealed class Elsa3TerminalPlacementRewrite : IElsa3NodeRewrite
{
    internal const string Done = "Done";
    private const string RootFlowchartType = "Elsa.Flowchart";
    private const string EndType = "Elsa.End";

    public Elsa3NodeRewriteKind Kind => Elsa3NodeRewriteKind.TerminalPlacement;

    public async ValueTask ApplyAsync(Elsa3RewriteContext context, CancellationToken cancellationToken)
    {
        if (!TryReadOutcomes(context, out var outcomes, out var property, out var script))
            return;

        var parent = context.Node.Parent;
        var inRootFlowchart = parent is not null &&
                              ReferenceEquals(parent, context.Plan.Definition.Root) &&
                              StringComparer.Ordinal.Equals(parent.Type, RootFlowchartType);

        // Elsa 3 End ends only its enclosing flowchart (a terminal node), so it converts only where that is the whole
        // definition: its root flowchart. This narrows spec 236 D-3 for reusable workflows (spec 239 FR-011).
        if (StringComparer.Ordinal.Equals(context.Activity.Type, EndType) && !inRootFlowchart)
        {
            context.Error(UnsupportedMode,
                "Elsa 3 'End' ends only the container it sits in: a flowchart stops there, and a Sequence skips the activities after it; the workflow goes on after that container. Elsa 4 has no activity that ends one container: its 'finish' ends the whole workflow.",
                "In Elsa 3, choose what the End is for and run the migration again. " +
                "To end only this container: remove the End and its connection (in a Sequence, also remove the activities after the End, which never ran), and make sure no other branch of the flowchart is still waiting at that point, because an End also cuts those off and a flowchart without it waits for them. " +
                "To end the whole workflow: replace the End with a Complete activity; a Complete ends the whole workflow from any depth (in a workflow usable as an activity: that activity), in Elsa 3 and after conversion. " +
                "Before: a For Each body flowchart 'AcmeCheckOrder -> End'. After, ending only the body: 'AcmeCheckOrder' with nothing connected after it. " +
                "Check: run the workflow in Elsa 3 after the change and confirm the activities after the container still run (first choice) or no longer run (second choice), as intended.");
            return;
        }

        if (context.IsReusable)
        {
            await ApplyReusableAsync(context, outcomes, script, property, cancellationToken);
            return;
        }

        // A workflow that is not reusable ends with Elsa 4 'finish', which names one outcome. Several outcomes convert
        // only in a reusable workflow, whose graph Complete passes all of them to its caller (spec 1208 FR-029).
        if (script is { } computed)
        {
            // Spec 1248: 'finish' takes the script as its outcome expression. Nothing routes on a plain workflow's outcome,
            // so any non-empty name finishes it; a list or another value stops the run with an incident.
            context.SetProperty(Elsa3IntrinsicContracts.OutcomeKey, Elsa3TypedValues.CreateExpression("Object", "JavaScript", computed.GetProperty("expression").GetProperty("value").GetString()!));
            return;
        }

        if (outcomes.Count > 1)
        {
            context.Error(UnsupportedMode,
                $"This Complete names several outcomes ({string.Join(", ", outcomes)}). This workflow is not usable as an activity, and Elsa 4 ends such a workflow with 'finish', which names one outcome.",
                "In Elsa 3, name one outcome in this Complete, or mark the workflow usable as an activity (the 'Usable as activity' setting) so that the workflows that use it can connect every outcome it completes with. Then run the migration again.",
                property);
            return;
        }

        context.SetProperty(Elsa3IntrinsicContracts.OutcomeKey, Elsa3TypedValues.CreateLiteral("String", outcomes[0]));
    }

    /// <summary>The graph Complete activity spec 237 adds: it ends the nearest reusable activity from any depth.</summary>
    internal const string CompleteActivityTypeKey = "Elsa.Complete";

    private const string CompleteOutcomeKey = "outcome";
    private const string CompleteOutcomesKey = "outcomes";
    private const string CompleteComputedOutcomeKey = "computedOutcome";

    /// <summary>
    /// The reusable-workflow branch (plan D-1 to D-4): at any depth, one graph <c>Complete</c> node whose literal
    /// <c>outcome</c> is the outcome's reference key (<c>Done</c> → <c>done</c>), or whose literal <c>outcomes</c> list
    /// holds the reference keys of several outcomes (spec 1208 FR-029). Each outcome is recorded so the converter declares
    /// it on the activity contract (D-5 to D-7).
    /// </summary>
    private static async ValueTask ApplyReusableAsync(Elsa3RewriteContext context, IReadOnlyList<string> outcomes, JsonElement? script, string property, CancellationToken cancellationToken)
    {
        var resolution = await context.Resolver.ResolveCatalogTypeKeyAsync(CompleteActivityTypeKey, cancellationToken);
        if (resolution.Failure is { } failure)
        {
            context.Error(failure.Code, failure.Message, failure.Guidance);
            return;
        }

        context.Activity.AdditionalProperties.Remove(Elsa3IntrinsicContracts.OutcomeKey);
        // The Elsa 3 member shares its name with the Elsa 4 'outcomes' input; the Elsa 4 value replaces it.
        context.RemoveProperty("Outcomes");
        context.Node.Resolved = resolution.Activity! with { Entry = context.Node.Resolved?.Entry };
        context.Node.Intrinsic = null;
        if (script is { } computed)
        {
            // Spec 1248: the Elsa 3 script carries over to the computed outcome, converted as every script is. It may name
            // any declared outcome, so each one (and Done) is recorded: the activity declares exactly those, and none is
            // dropped as unreached. The boundary faults a value that names none of them.
            context.SetProperty(CompleteComputedOutcomeKey, computed);
            var declared = (context.Plan.Definition.Outcomes ?? []).Where(outcome => !string.IsNullOrEmpty(outcome)).Append(Done).Distinct(StringComparer.Ordinal).ToArray();
            context.Warning(ComputedOutcomeUndeclared,
                $"A script computes the outcome of this Complete. When the value names none of the workflow's outcomes ('{string.Join("', '", declared)}'), Elsa 3 followed no connection in the workflow that uses this one; Elsa 4 stops that workflow with an error (a fault).",
                "No action is needed when the script always gives one of those outcomes. When it can give another value, declare one more outcome in Elsa 3, such as 'Other', let the script return it for every other value, and run the migration again.",
                property);
            foreach (var outcome in declared)
                context.Plan.CompleteOutcomes.Add((outcome, Elsa3ConversionDiagnostics.NodeId(context.Activity), context.Node.JsonPath));
            return;
        }

        if (outcomes.Count == 1)
        {
            context.SetProperty(CompleteOutcomeKey, Elsa3TypedValues.CreateLiteral("String", Elsa3OutcomeKey.ReferenceKey(outcomes[0])));
        }
        else
        {
            var keys = new JsonArray(outcomes.Select(outcome => (JsonNode?)Elsa3OutcomeKey.ReferenceKey(outcome)).ToArray());
            context.SetProperty(CompleteOutcomesKey, Elsa3TypedValues.CreateLiteral("List<String>", keys));
        }

        foreach (var outcome in outcomes)
            context.Plan.CompleteOutcomes.Add((outcome, Elsa3ConversionDiagnostics.NodeId(context.Activity), context.Node.JsonPath));
    }

    /// <summary>
    /// The literal outcomes a Complete names, distinct and in order (<c>Done</c> when none; End always <c>Done</c>), or
    /// reports why they cannot be read. A JavaScript outcome is returned as <paramref name="script"/>, typed as the
    /// graph Complete's computed outcome (spec 1248); an outcome given by an expression in another language stays refused.
    /// </summary>
    private static bool TryReadOutcomes(Elsa3RewriteContext context, out IReadOnlyList<string> outcomes, out string property, out JsonElement? script)
    {
        outcomes = [Done];
        script = null;
        if (!context.TryGetProperty("Outcomes", out property, out var value) || !Elsa3TypedValues.IsBound(value))
            return true;

        if (!TryReadNameList(value, out var text, out var names))
        {
            if (Elsa3TypedValues.TryGetExpression(value, out var type, out var source) &&
                string.Equals(type, "JavaScript", StringComparison.OrdinalIgnoreCase) &&
                source.ValueKind == JsonValueKind.String)
            {
                script = Elsa3TypedValues.CreateExpression("Object", "JavaScript", source.GetString()!);
                return true;
            }

            context.Error(UnsupportedMode,
                "The outcome is set by an expression that is not JavaScript; Elsa 4 computes an outcome only from JavaScript.",
                "In Elsa 3, type the outcome names as fixed text, or compute them with a JavaScript expression, and run the migration again.",
                property);
            return false;
        }

        if (names is null)
        {
            context.Error(UnsupportedMode,
                "The Outcomes value is neither one outcome name nor a JSON list of outcome names.",
                "In Elsa 3, give Outcomes one name, such as 'Approved', or a JSON list of names, such as '[\"Approved\", \"Rejected\"]', and run the migration again.",
                property);
            return false;
        }

        var distinct = names.Distinct(StringComparer.Ordinal).ToArray();
        outcomes = distinct.Length == 0 ? [Done] : distinct;
        return true;
    }

    /// <summary>
    /// Reads a list of names (Complete outcomes, FlowFork branches) from a literal or an Object expression: one name, or a
    /// JSON string or string array. False when the value is any other expression, which only Elsa 3 can evaluate;
    /// <paramref name="names"/> is null when the value is literal but not a name list.
    /// </summary>
    internal static bool TryReadNameList(JsonElement value, out string text, out IReadOnlyList<string>? names)
    {
        text = string.Empty;
        names = null;
        string? read = null;
        if (Elsa3TypedValues.TryGetLiteral(value, out var literal))
            read = literal;
        else if (Elsa3TypedValues.TryGetExpression(value, out var type, out var expression) &&
                 string.Equals(type, "Object", StringComparison.OrdinalIgnoreCase))
            read = expression.ValueKind == JsonValueKind.String ? expression.GetString() : expression.GetRawText();

        if (read is null)
            return false;
        text = read;
        names = ParseOutcomes(read);
        return true;
    }

    private static IReadOnlyList<string>? ParseOutcomes(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
            return [];
        if (!trimmed.StartsWith('[') && !trimmed.StartsWith('"'))
            return [trimmed];
        try
        {
            using var document = JsonDocument.Parse(trimmed);
            return document.RootElement.ValueKind switch
            {
                JsonValueKind.String => [document.RootElement.GetString()!],
                JsonValueKind.Array when document.RootElement.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String) =>
                    document.RootElement.EnumerateArray().Select(item => item.GetString()!).Where(item => item.Length > 0).ToArray(),
                _ => null
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
