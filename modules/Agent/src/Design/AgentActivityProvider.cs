using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;

namespace Elsa.Agent.Design;

/// <summary>Lets an agent be authored as an activity: its contract, its validation and the migration of its manifest.</summary>
internal sealed class AgentActivityProvider(AgentPublicationPreparer preparer) : IActivityProvider, IActivityProviderDiagnosticCatalog
{
    public string ProviderKey => AgentRuntimeIds.ProviderKey;

    public IReadOnlySet<string> SupportedManifestSchemas => AgentManifestReader.SupportedSchemas;

    public IReadOnlyList<ActivityProviderDiagnosticDescriptor> DiagnosticDescriptors => AgentDiagnostics.Public;

    public ActivityProviderAuthoringCapabilities AuthoringCapabilities { get; } = new("Agent",
        [new(AgentRuntimeIds.ManifestSchema, true, new HashSet<string>(StringComparer.Ordinal) { AgentRuntimeIds.ManifestSchema }),
            new(AgentRuntimeIds.ContinuityManifestSchema, true, new HashSet<string>(StringComparer.Ordinal) { AgentRuntimeIds.ManifestSchema, AgentRuntimeIds.ContinuityManifestSchema })], new([AgentOutcome.Done]));

    public ValueTask<ActivityContractProposal> ProposeContractAsync(ActivityProviderContractProposalRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new List<ActivityDiagnostic>();
        var manifest = AgentManifestReader.Read(request.Manifest, AgentDiagnostics.ProviderSubject, diagnostics);
        var current = request.Contract.Outcomes.FirstOrDefault(x => x.ReferenceKey == AgentOutcome.Done.ReferenceKey);
        var changes = new List<ActivityContractProposalChange>();
        if (!AgentOutcome.IsDone(current)) changes.Add(new("outcome:done", current is null ? ActivityContractProposalOperation.Add : ActivityContractProposalOperation.Replace,
            ActivityContractMemberKind.Outcome, AgentOutcome.Done.ReferenceKey, Outcome: AgentOutcome.Done));
        if (manifest is not null && request.Manifest.SchemaVersion == AgentRuntimeIds.ContinuityManifestSchema)
        {
            changes.AddRange(AgentControlContract.Propose(request.Contract, manifest.AllowContinuity));
            diagnostics.AddRange(AgentControlContract.Validate(request.Contract, manifest.AllowContinuity, proposing: true).Select(x => AgentDiagnostics.Problem(x.Code, x.Message, AgentDiagnostics.ProviderSubject, x.Path)));
        }
        return ValueTask.FromResult(new ActivityContractProposal(changes, diagnostics));
    }

    public async ValueTask<IReadOnlyList<ActivityDiagnostic>> ValidateAsync(ActivityProviderManifest manifest, ActivityContract contract, CancellationToken cancellationToken = default) =>
        (await preparer.PrepareAsync(manifest, contract, AgentDiagnostics.ProviderSubject, cancellationToken)).Diagnostics;

    public ValueTask<ActivityManifestMigration> MigrateAsync(ActivityManifestMigrationRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new List<ActivityDiagnostic>();
        var manifest = AgentManifestReader.Read(request.Source, AgentDiagnostics.ProviderSubject, diagnostics);
        if (!AgentManifestReader.SupportedSchemas.Contains(request.TargetSchemaVersion) || request.Source.SchemaVersion == AgentRuntimeIds.ContinuityManifestSchema && request.TargetSchemaVersion == AgentRuntimeIds.ManifestSchema)
            diagnostics.Add(AgentDiagnostics.Problem("agent.manifest.migration", "This agent manifest migration is unsupported.", AgentDiagnostics.ProviderSubject));
        return ValueTask.FromResult(new ActivityManifestMigration(manifest is not null && diagnostics.Count == 0 ? request.Source with { SchemaVersion = request.TargetSchemaVersion, Payload = request.Source.Payload.Clone() } : null, diagnostics));
    }
}
