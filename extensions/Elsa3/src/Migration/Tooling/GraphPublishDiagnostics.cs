using System.Collections.Concurrent;
using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa3.Activities.Design.Import.Services;

namespace Elsa3.Migration.Tooling;

/// <summary>One diagnostic of the graph provider as it reported it, with the body node its pointer lies in.</summary>
internal sealed record RecordedGraphDiagnostic(string Code, ActivityDiagnosticSeverity Severity, string Message, string? NodeId);

/// <summary>One built-in step (an Elsa 4 intrinsic) of a reusable activity's converted body: its node and which step it is.</summary>
internal sealed record RecordedBodyStep(string NodeId, string ActivityVersionId);

/// <summary>
/// The report's words for a publication that Elsa 4 refuses because the host lacks the part that runs a step
/// (<c>activity.runtime.consumer-schema-unsupported</c>, <c>activity.runtime.consumer-missing</c>). No change in the
/// Elsa 3 definition lifts it, so the finding says so, and names the steps of the converted body that need the part
/// when the run can tell which they are.
/// </summary>
internal static class RuntimeConsumerRefusal
{
    public const string SchemaUnsupported = "activity.runtime.consumer-schema-unsupported";
    public const string Missing = "activity.runtime.consumer-missing";

    /// <summary>The report text when the steps that need the missing part are not known.</summary>
    public const string GeneralText = "The Elsa 4 host that runs this migration lacks a part that this definition needs to run, so Elsa 4 did not publish it. The definition itself converted.";

    /// <summary>The report guidance: nothing to change in Elsa 3, and no promise of when a host will have the part.</summary>
    public const string Guidance =
        "No change in the Elsa 3 workflow lifts this: the definition converted, and the Elsa 4 host that runs the migration cannot run it. " +
        "Leave the definition as it is, and run the migration again on an Elsa 4 host that supports what this finding names. " +
        "Until then this definition is not published, and every workflow that uses it stays blocked.";

    // The built-in steps of a reusable body, by the descriptor schema each one needs of the 'intrinsic' consumer, and
    // what each does in words an Elsa 3 author knows.
    private static readonly IReadOnlyDictionary<string, (string Schema, string Does)> Steps = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["elsa.intrinsic.set@1"] = ("1", "sets a variable (Set Variable)"),
        ["elsa.intrinsic.set-correlation-id@1"] = ("1", "sets the correlation id (Correlate)"),
        ["elsa.intrinsic.set-instance-name@1"] = ("1", "sets the instance name (Set Name)"),
        ["elsa.intrinsic.set-output@1"] = ("2", "sets an output of the reusable workflow (Set Output)"),
    };

    public static bool Is(string code) => code is SchemaUnsupported or Missing;

    /// <summary>The body steps that need the consumer and schema the diagnostic names; none when that cannot be told.</summary>
    public static IEnumerable<(RecordedBodyStep Step, string Does)> StepsNeeding(ActivityDiagnostic diagnostic, IReadOnlyList<RecordedBodyStep> body)
    {
        if (diagnostic.Metadata is not { } metadata ||
            !metadata.TryGetValue("consumerKey", out var consumer) || consumer != "intrinsic" ||
            !metadata.TryGetValue("schemaVersion", out var schema))
            yield break;

        foreach (var step in body)
            if (Steps.TryGetValue(step.ActivityVersionId, out var known) && known.Schema == schema)
                yield return (step, known.Does);
    }

    public static string StepText(string does, string elsa4Message) =>
        $"The Elsa 4 host that runs this migration cannot run this step inside a reusable workflow: it {does}. So Elsa 4 did not publish the reusable workflow. The step itself converted. Elsa 4 reported: {elsa4Message}";

    public static string GeneralTextWith(string elsa4Message) => $"{GeneralText} Elsa 4 reported: {elsa4Message}";

    /// <summary>The built-in steps in a graph manifest, in document order, each node once.</summary>
    public static IReadOnlyList<RecordedBodyStep> BodySteps(JsonElement manifest)
    {
        var steps = new List<RecordedBodyStep>();
        Walk(manifest);
        return steps;

        void Walk(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray()) Walk(item);
                return;
            }
            if (element.ValueKind != JsonValueKind.Object)
                return;
            if (element.TryGetProperty("nodeId", out var id) && id.ValueKind == JsonValueKind.String &&
                element.TryGetProperty("activityVersionId", out var version) && version.ValueKind == JsonValueKind.String &&
                version.GetString() is { } versionId && versionId.StartsWith("elsa.intrinsic.", StringComparison.Ordinal) &&
                id.GetString() is { } nodeId && steps.All(step => step.NodeId != nodeId))
                steps.Add(new RecordedBodyStep(nodeId, versionId));
            foreach (var member in element.EnumerateObject()) Walk(member.Value);
        }
    }
}

/// <summary>
/// The report's words for a workflow the Elsa 4 host refuses to serve (<c>definition_unsupported</c>): the host met a
/// step or a value it does not run. The host's own message names the step and says why; the report keeps it, and
/// names the step as the finding's node.
/// </summary>
internal static partial class HostRefusal
{
    public const string Code = "definition_unsupported";

    /// <summary>
    /// The host's advice speaks to an author in Elsa 4 Studio; the migrating engineer changes the Elsa 3 source, or
    /// nothing at all when the step is right and the host cannot run it.
    /// </summary>
    public const string Guidance =
        "This is a limit of the Elsa 4 host that runs the migration, at the step this finding names; the message says what the host does not run. " +
        "Its advice speaks to an author in Elsa 4 Studio. When the same change can be made at that step in the Elsa 3 workflow, make it there and run the migration again. " +
        "When it cannot, no change in the Elsa 3 workflow lifts this: leave the definition as it is, and run the migration again on an Elsa 4 host that runs this step.";

    /// <summary>
    /// The node and the text of the host's refusal, as the kernel host writes it:
    /// <c>binding-unsupported: Node 'Name' (nodeId), input 'x': reason</c>, or <c>Node 'nodeId': reason</c> for a
    /// step without a name. The host writes the name as it is, so a name may hold a quote: the node id in brackets
    /// ends the name. A step without a name is read first, so a quote and brackets later in the reason are not taken
    /// for a node. A message in another form keeps its text and names no node.
    /// </summary>
    public static (string? NodeId, string Text) Read(string message)
    {
        var match = Refusal().Match(message);
        if (!match.Success)
            return (null, message);
        var nodeId = match.Groups["id"].Success ? match.Groups["id"].Value : match.Groups["name"].Value;
        return (nodeId.Length == 0 ? null : nodeId, message[(match.Groups["kind"].Length + 2)..]);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?<kind>[a-z][a-z-]*): Node '(?:(?<name>[^']*)'(?=, input '|: )|(?<name>.*?)' \((?<id>[^()']*)\))(?:, input '[^']*')?: ", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Refusal();
}

/// <summary>
/// What the graph provider itself said about each reusable activity draft the run could not compile. Publishing reports
/// provider diagnostics through <c>ActivityProviderDiagnosticSanitizer</c>, which keeps only a code and declared static
/// text, because a provider is an extension boundary. The migration CLI runs on the engineer's own machine over the
/// engineer's own definitions, and the graph it compiles is the one this import converted, so its composition (and only
/// its composition) keeps what the first-party graph provider reported: which body node, and why.
/// </summary>
internal sealed class GraphPublishDiagnosticRecorder
{
    private readonly ConcurrentDictionary<string, IReadOnlyList<RecordedGraphDiagnostic>> _byDraft = new(StringComparer.Ordinal);

    public void Record(string draftId, IReadOnlyList<RecordedGraphDiagnostic> diagnostics) => _byDraft[draftId] = diagnostics;

    public IReadOnlyList<RecordedGraphDiagnostic> Find(string draftId) => _byDraft.GetValueOrDefault(draftId) ?? [];

    private readonly ConcurrentDictionary<string, IReadOnlyList<RecordedBodyStep>> _stepsByDraft = new(StringComparer.Ordinal);

    /// <summary>Keeps the built-in steps of a draft's body, so a refusal for a missing host part can name them.</summary>
    public void RecordBodySteps(string draftId, IReadOnlyList<RecordedBodyStep> steps) => _stepsByDraft[draftId] = steps;

    public IReadOnlyList<RecordedBodyStep> BodySteps(string draftId) => _stepsByDraft.GetValueOrDefault(draftId) ?? [];

    /// <summary>
    /// The provider's message in words an Elsa 3 author knows, where its own words are Elsa 4's: the provider's text
    /// follows, because it carries the two types.
    /// </summary>
    public const string SetOutputBindingInvalid = "activity.graph.set-output-binding-invalid";

    public static string MessageFor(string code, string message) =>
        // The code covers every way the value fails to bind; only the type mismatch gets the sentence about types.
        code == "activity.graph.set-output-binding-invalid" && message.Contains("expects '", StringComparison.Ordinal) && message.Contains("declares result type", StringComparison.Ordinal)
        ? "The value of this Set Output does not have the type of the output it sets, and Elsa 4 does not convert it on the write. " +
          $"Elsa 4 reported (its \"input 'value'\" is the value of the Set Output, and a \"portable expression\" is a JavaScript or Liquid expression): {message}"
        : message;

    /// <summary>
    /// What a graph warning means for the migration. A warning refuses nothing, so the words for a refusal do not fit
    /// it: the reusable workflow converts with it, and a change in Elsa 3 is the author's choice.
    /// </summary>
    public static string WarningGuidanceFor(string code) => code switch
    {
        "activity.graph.unordered-variable-write" =>
            "This is a warning, not a refusal; nothing has to change for the migration. The steps the message names write the same variable, and nothing in the workflow fixes which of them runs last. " +
            "Elsa 4 may run them in another order than Elsa 3 did, so the variable can end with another value. " +
            "To fix the order in Elsa 3: connect the steps one after the other, or let each write a variable of its own and combine those in one step after the branches join.",
        "activity.graph.duplicate-capture-target" =>
            "This is a warning, not a refusal; nothing has to change for the migration. The step this finding names stores several of its outputs in one variable, and the variable keeps only one of them. " +
            "In Elsa 3, give each output a variable of its own.",
        _ =>
            "This is a warning, not a refusal; nothing has to change for the migration. The message says what Elsa 4 noticed at the step this finding names."
    };

    /// <summary>
    /// What to change in the Elsa 3 source for a graph refusal of a converted reusable workflow. The provider's own
    /// remediation speaks to a Studio author who edits the Elsa 4 graph, which the next migration run overwrites.
    /// </summary>
    public static string GuidanceFor(string code) => code switch
    {
        "activity.graph.body-capture-type-incompatible" =>
            "Elsa 3 stored a captured output as the step gave it, and converted it to the variable's type only later: when the workflow was loaded again after it had suspended, or once a JavaScript expression that uses the variable through 'variables.Name' had run. A reusable workflow in Elsa 4 stores an output only in a variable of the output's own type or of type Object; it does not convert on a capture. " +
            "In Elsa 3, at the step this finding names, change the type of the variable that captures the output to the output's type (the message gives both types) or to Object, and run the migration again. " +
            "Before: variable 'AcmeResult' of type String captures the result of a Run JavaScript step (type Object). After: variable 'AcmeResult' of type Object captures it. " +
            "Check every reader of that variable: it now always gets the value as the step gave it, never converted (a number stays a number, also after the workflow has suspended and resumed), in Elsa 3 as well. Where a reader needs the old form, convert there, for example 'String(getAcmeResult())'. " +
            "When the variable has a default value and its type was not String: Elsa 3 read the default text as that type (the text 'False' as the Boolean false); in an Object variable the default is the text itself, which a script treats as true. " +
            "Unless every path writes the variable before it is read, clear the default and give the start value with a Set Variable that runs before anything reads the variable: place it before the workflow's first activity, or directly after the trigger when the workflow starts with one (a trigger has to stay first). Its JavaScript value is the real value ('return false;').",
        "activity.graph.set-output-binding-invalid" =>
            "Elsa 3 converted the value of a Set Output to the declared type of the output when it stored it. In a reusable workflow in Elsa 4 a Set Output accepts only a value whose type is known to be the output's type; " +
            "a JavaScript or Liquid value has no known type, and nothing converts it on the write (the message gives the type the output expects and the type the expression declares). " +
            "In Elsa 3, in the reusable workflow's declared outputs, change the type of the output this Set Output names to Object, and run the migration again; the Set Output and its expression stay as they are. " +
            "Before: output 'AcmeHasErrors' declared Boolean, set from 'return acmeErrors.length > 0;'. After: output 'AcmeHasErrors' declared Object, set from the same script. " +
            "Check two things, because the output now holds exactly what the expression gives, in Elsa 3 as well. First, the expression: when it already gives a value of the old type, nothing changes; when it does not, make it, for example 'return Boolean(acmeFlag);' or 'return String(acmeOrder.total);'. " +
            "Second, every workflow that uses this activity and reads the output: it gets the value as the expression gave it, and an activity input of type String, number or Boolean bound straight to the output has to read it through a JavaScript expression that makes that type.",
        "activity.graph.script-write" or "activity.graph.variable-reference" =>
            "Elsa 3 let a step write any variable in scope, a loop's current value included. In Elsa 4 a step of a reusable workflow writes only variables the reusable workflow, or a container around the step, declares; a loop's current item and index are read-only. " +
            "In Elsa 3, at the step this finding names, write a variable the reusable workflow declares (declare one when there is none), and run the migration again. " +
            "Before: a script inside a For Each sets the loop's own variable, 'setCurrentValue(acmeLine.total)'. After: the reusable workflow declares variable 'AcmeTotal', and the script calls 'setAcmeTotal(acmeLine.total)'. " +
            "Check every step that read the old variable after this write: it has to read the new one.",
        "activity.graph.body-input-unknown" =>
            "A step of this reusable workflow reads an input the converted reusable workflow does not declare. Elsa 3 resolved such a name when the step ran; Elsa 4 resolves it before the reusable workflow can be published. " +
            "In Elsa 3, at the step this finding names, read an input the reusable workflow declares: add the input to the workflow, or correct the name the step reads, and run the migration again. " +
            "Before: the workflow declares input 'AcmeOrderId' and a step reads 'getAcmeOrderID()'. After: the step reads 'getAcmeOrderId()'. " +
            "When the step already reads a declared input, the converter produced this: report a converter gap with this definition.",
        "activity.graph.body-variable-unknown" or "activity.graph.body-variable-scope-invisible" or "activity.graph.body-capture-target-unknown" =>
            "A step of this reusable workflow reads, writes or captures into a variable that is not visible to it in the converted reusable workflow. Elsa 3 resolved a variable when the step ran; Elsa 4 resolves it before the reusable workflow can be published, and a step sees only the workflow's variables and those of the containers around it. " +
            "In Elsa 3, at the step this finding names, use a variable the reusable workflow declares, or move the variable's declaration from an inner container to the workflow, and run the migration again. " +
            "Before: variable 'AcmeTotal' is declared on a Sequence, and a step outside that Sequence captures its result into it. After: 'AcmeTotal' is declared on the workflow. " +
            "Check that no other container declares a variable of the same name: the step would then use the nearest one. When the step already uses a visible variable, the converter produced this: report a converter gap with this definition.",
        "activity.graph.body-producer-unknown" =>
            "A step of this reusable workflow reads the output of a step that is not part of the converted reusable workflow. Elsa 3 resolved an activity's output when the reader ran; Elsa 4 resolves it before the reusable workflow can be published. " +
            "In Elsa 3, at the step this finding names, read the output of a step inside this reusable workflow, or capture that output into a variable and read the variable, and run the migration again. " +
            "Before: a script reads 'getOutputFrom('AcmeLookup')' and no activity of this workflow is named 'AcmeLookup'. After: the script reads the output of the activity as it is named in this workflow. " +
            "When the step already reads a step of this workflow, the converter produced this: report a converter gap with this definition.",
        _ =>
            "This is Elsa 4's refusal of the reusable workflow as the converter produced it; the message says which rule the step breaks. " +
            "In Elsa 3, change the step this finding names so the rule holds, and run the migration again. " +
            "When the Elsa 3 step gives no cause for it, the converter produced this: report a converter gap with this definition and this finding."
    };
}

/// <summary>
/// Decorates the compiler registry of the migration CLI's shell: when the graph provider's compilation comes back with
/// an error, the same request is compiled once more by the graph provider directly, and its diagnostics are recorded
/// for the report. What publishing itself sees and decides is unchanged.
/// </summary>
internal sealed class RecordingCompilerRegistry(
    IActivityTemplateProviderCompilerRegistry inner,
    IEnumerable<IActivityTemplateProviderCompiler> compilers,
    GraphPublishDiagnosticRecorder recorder) : IActivityTemplateProviderCompilerRegistry
{
    private readonly IActivityTemplateProviderCompiler? _graph =
        compilers.FirstOrDefault(compiler => StringComparer.Ordinal.Equals(compiler.ProviderKey, ReusableActivityImportDrafts.GraphProviderKey));

    public void Add(IActivityTemplateProviderCompiler compiler) => inner.Add(compiler);

    public IActivityTemplateProviderCompiler Resolve(string providerKey, string manifestSchemaVersion) =>
        Wrap(inner.Resolve(providerKey, manifestSchemaVersion));

    public bool TryResolve(string providerKey, string manifestSchemaVersion, out IActivityTemplateProviderCompiler? compiler)
    {
        if (!inner.TryResolve(providerKey, manifestSchemaVersion, out compiler))
            return false;
        compiler = Wrap(compiler!);
        return true;
    }

    private IActivityTemplateProviderCompiler Wrap(IActivityTemplateProviderCompiler guarded) =>
        _graph is not null && StringComparer.Ordinal.Equals(guarded.ProviderKey, ReusableActivityImportDrafts.GraphProviderKey)
            ? new RecordingCompiler(guarded, _graph, recorder)
            : guarded;

    private sealed class RecordingCompiler(
        IActivityTemplateProviderCompiler guarded,
        IActivityTemplateProviderCompiler graph,
        GraphPublishDiagnosticRecorder recorder) : IActivityTemplateProviderCompiler
    {
        public string ProviderKey => guarded.ProviderKey;
        public string CompilerFingerprint => guarded.CompilerFingerprint;
        public IReadOnlySet<string> SupportedManifestSchemas => guarded.SupportedManifestSchemas;

        public async ValueTask<ActivityTemplateCompilation> CompileAsync(ActivityTemplateCompilationRequest request, CancellationToken cancellationToken = default)
        {
            // A body that compiles can still be refused for a part the host lacks; the report then names these steps.
            recorder.RecordBodySteps(request.DraftId, RuntimeConsumerRefusal.BodySteps(request.Provider.Payload));
            var result = await guarded.CompileAsync(request, cancellationToken);
            // Warnings are kept too: a draft refused for another reason (a part the host lacks) still reports them,
            // and the guarded compiler's copy of a warning has lost its message and its place.
            if (result.Diagnostics.Count == 0)
                return result;

            try
            {
                var own = await graph.CompileAsync(request, cancellationToken);
                recorder.Record(request.DraftId, own.Diagnostics
                    .Select(diagnostic => new RecordedGraphDiagnostic(diagnostic.Code, diagnostic.Severity, diagnostic.Message,
                        NodeIdAt(request.Provider.Payload, diagnostic.Location?.JsonPointer)))
                    .ToArray());
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // The provider failed outright; publishing already reports that, with nothing to locate.
            }

            return result;
        }

        /// <summary>The <c>nodeId</c> of the innermost body node the pointer passes through.</summary>
        private static string? NodeIdAt(JsonElement manifest, string? pointer)
        {
            if (string.IsNullOrEmpty(pointer) || pointer[0] != '/')
                return null;

            string? nodeId = null;
            var current = manifest;
            foreach (var raw in pointer.Split('/').Skip(1))
            {
                var segment = raw.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
                if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty(segment, out var member))
                    current = member;
                else if (current.ValueKind == JsonValueKind.Array && int.TryParse(segment, out var index) && index >= 0 && index < current.GetArrayLength())
                    current = current[index];
                else
                    break;

                if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty("nodeId", out var id) && id.ValueKind == JsonValueKind.String)
                    nodeId = id.GetString();
            }

            return nodeId;
        }
    }
}
