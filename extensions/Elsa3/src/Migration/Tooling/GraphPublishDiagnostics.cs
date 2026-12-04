using System.Collections.Concurrent;
using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa3.Activities.Design.Import.Services;

namespace Elsa3.Migration.Tooling;

/// <summary>One diagnostic of the graph provider as it reported it, with the body node its pointer lies in.</summary>
internal sealed record RecordedGraphDiagnostic(string Code, ActivityDiagnosticSeverity Severity, string Message, string? NodeId);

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

    /// <summary>
    /// What to change in the Elsa 3 source for a graph refusal of a converted reusable workflow. The provider's own
    /// remediation speaks to a Studio author who edits the Elsa 4 graph, which the next migration run overwrites.
    /// </summary>
    public static string GuidanceFor(string code) => code switch
    {
        "activity.graph.body-capture-type-incompatible" =>
            "In Elsa 3, at the step this finding names, change the type of the variable that receives this output to the output's type, or to Object, and run the migration again.",
        "activity.graph.script-write" or "activity.graph.variable-reference" =>
            "In Elsa 3, declare the variable this step writes on the reusable workflow itself (or on a container around the step), or write another variable. A loop's current item and index cannot be written. Then run the migration again.",
        "activity.graph.body-input-unknown" =>
            "In Elsa 3, at the step this finding names, read only inputs the reusable workflow declares: add the input to the workflow, or change the step to read a declared one. If the step already does, report a converter gap with this definition.",
        "activity.graph.body-variable-unknown" or "activity.graph.body-variable-scope-invisible" or "activity.graph.body-capture-target-unknown" =>
            "In Elsa 3, at the step this finding names, read and write only variables the reusable workflow declares, or variables of a container around the step. If the step already does, report a converter gap with this definition.",
        "activity.graph.body-producer-unknown" =>
            "In Elsa 3, at the step this finding names, read only outputs of steps inside this reusable workflow. If the step already does, report a converter gap with this definition.",
        _ => "This is Elsa 4's refusal of the reusable workflow as converted. In Elsa 3, change the step this finding names so the refusal no longer applies, or report a converter gap when the converter produced it, and run the migration again."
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
            var result = await guarded.CompileAsync(request, cancellationToken);
            if (result.Diagnostics.All(diagnostic => diagnostic.Severity != ActivityDiagnosticSeverity.Error))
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
