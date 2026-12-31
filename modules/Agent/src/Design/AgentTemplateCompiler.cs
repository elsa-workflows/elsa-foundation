using System.Text;
using System.Text.Json;
using Elsa.Activities;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using ActivityInputContract = Elsa.Workflows.Runtime.Core.Models.ActivityInputContract;
using RuntimeContract = Elsa.Workflows.Runtime.Core.Models.ActivityContract;

namespace Elsa.Agent.Design;

/// <summary>
/// Compiles an agent into an activity with one background child that calls the model. The generic publisher
/// does every durable write and guards against concurrent publications.
/// </summary>
internal sealed class AgentTemplateCompiler(
    AgentPublicationPreparer preparer,
    AgentCompatibility compatibility) : IActivityTemplateProviderCompiler, IActivityProviderDiagnosticCatalog
{
    public string CompilerFingerprint => "elsa.agent/compiler/2.2.0";

    public string ProviderKey => AgentRuntimeIds.ProviderKey;

    public IReadOnlySet<string> SupportedManifestSchemas => AgentManifestReader.SupportedSchemas;

    public IReadOnlyList<ActivityProviderDiagnosticDescriptor> DiagnosticDescriptors => AgentDiagnostics.Public;

    public async ValueTask<ActivityTemplateCompilation> CompileAsync(ActivityTemplateCompilationRequest request, CancellationToken cancellationToken = default)
    {
        var prepared = await preparer.PrepareAsync(request.Provider, request.Contract, new(request.SubjectKind, request.DraftId, request.DefinitionId, Revision: request.Revision), cancellationToken);
        if (prepared.Descriptor is null)
            return new(null, [], [], [], new(0, 0, 0, 0, 0, 0, 0), request.ProviderFingerprint, [], prepared.Diagnostics);

        var payload = JsonSerializer.SerializeToElement(prepared.Descriptor, options: AgentJson.Options);
        var descriptorSchema = prepared.Descriptor.InvocationControlsProfile is null ? AgentRuntimeIds.DescriptorSchema : AgentRuntimeIds.ContinuityDescriptorSchema;
        var workerPayload = JsonSerializer.SerializeToElement(new { role = "model-turn" }, Elsa.Serialization.Core.JsonBaseline.Options);
        var workerContract = new RuntimeContract(AgentRuntimeIds.TurnCapability, "1", AgentRuntimeIds.ConsumerKey, workerPayload, [],
            new(new("String"), true, ActivityValuePolicy.Default, [new("Result", "$", new("String"), true, ActivityValuePolicy.Default)]),
            ["Done"], new(AgentRuntimeIds.ConsumerKey, AgentRuntimeIds.TurnCapability), SideEffectProfile.External, supportsBackgroundExecution: true);
        var worker = new ExecutableNode("model-turn", "model-turn", AgentRuntimeIds.TurnCapability, "1",
            new RuntimeActivityDescriptor(AgentRuntimeIds.ConsumerKey, descriptorSchema, workerPayload),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), ActivityExecutionPlacement.Background,
            activityContract: workerContract);
        var contract = BuildRuntimeContract(request, payload);
        var root = new ExecutableNode("agent", "agent", request.ActivityTypeKey, request.CandidateVersion,
            new RuntimeActivityDescriptor(AgentRuntimeIds.ConsumerKey, descriptorSchema, payload),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(),
            [new ExecutableChildSlot("model-turn", [worker])], activityContract: contract);
        return new(root, [],
            [new(AgentRuntimeIds.ConsumerKey, descriptorSchema)],
            request.Contract.Inputs.Select(x => x.StorageDriverKey).Concat(request.Contract.Outputs.Select(x => x.StorageDriverKey))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(x => new RuntimeStorageDriverRequirement(x)).ToArray(),
            new(2, 2, 0, 1, Encoding.UTF8.GetByteCount(payload.GetRawText()) + Encoding.UTF8.GetByteCount(workerPayload.GetRawText()), 0, request.Contract.Inputs.Count + request.Contract.Outputs.Count),
            request.ProviderFingerprint, await compatibility.FindChangesAsync(request, cancellationToken), prepared.Diagnostics);
    }

    private static RuntimeContract BuildRuntimeContract(ActivityTemplateCompilationRequest request, JsonElement payload)
    {
        var resultPolicy = ActivityValuePolicy.Default with { Lifecycle = ActivityValueLifecycle.Result };
        return new(request.ActivityTypeKey, request.CandidateVersion, AgentRuntimeIds.ConsumerKey, payload,
            request.Contract.Inputs.Select(x => new ActivityInputContract(x.ReferenceKey, x.Name,
                new(x.Type.Alias, x.Type.CollectionKind), x.IsRequired, !x.IsRequired || x.IsNullable,
                x.Default is not null, x.Default?.Value,
                ValuePolicyCombiner.ApplyInputDeclaration(ActivityValuePolicy.Default, x.HidesValue(), isCredential: false))),
            new(new("System.Text.Json.JsonElement"), true, resultPolicy,
                // A required member that accepts null keeps presence and null apart, so its projection is not required. Every stored member
                // accepts null (ADR 0045 §2); the conversation output is always produced, so its projection stays required.
                request.Contract.Outputs.Select(x => new ActivityResultProjectionContract(x.ReferenceKey, x.Name, new(x.Type.Alias, x.Type.CollectionKind), x.IsRequired && (!x.IsNullable || AgentControlContract.IsOutput(x)), resultPolicy, x.SourceRepresentation)),
                ValueRepresentation.StructuredValue), ["Done"], new(AgentRuntimeIds.ConsumerKey, AgentRuntimeIds.FacadeCapability));
    }
}
