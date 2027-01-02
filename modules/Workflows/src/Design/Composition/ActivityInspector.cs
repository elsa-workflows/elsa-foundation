using Elsa.Activities;
using Elsa.Activities.Composition;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Workflows.Design.Core.Composition;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows.Design.Composition;

internal sealed record BoundRequirement(ActivityVersionKey Contract, string DefinitionId, ActivityStructureDescriptor Structure, SlotRequirement Rule)
{
    public bool Matches(Occurrence node) => Contract == node.Contract && node.Node.Structure is { } structure &&
        structure.Kind == Structure.Kind && structure.SchemaVersion == Structure.SchemaVersion;
}

internal sealed class ActivityInspector : IActivityComposition
{
    private readonly ActivityProjection _projection;
    private readonly RegisteredContracts _contracts;

    public ActivityInspector(RegisteredContracts contracts, ActivityProjection projection,
        IEnumerable<Action<ActivityCompositionOptions>> configurations)
    {
        _contracts = contracts;
        _projection = projection;
        var options = new ActivityCompositionOptions();
        var installed = contracts.Installed.ToArray();
        foreach (var configure in configurations)
            configure(options);
        options.Define<ReplaySafe>().Define<MayRunInBackground>();
        foreach (var registration in installed)
        {
            var key = RegisteredContracts.Contract(registration);
            var replay = registration.Descriptor.SideEffects == SideEffectProfile.ReplaySafe;
            var background = registration.Descriptor.Background != null;
            var facts = new Declarations()
                .For<ReplaySafe>(key, replay, replay
                    ? "The engine permits replay from the same commit."
                    : "The engine requires a commit before execution. This alone does not prove an external effect.")
                .For<MayRunInBackground>(key, background, background
                    ? "Registered for background execution."
                    : "No background worker is registered for this activity.");
            options.Catalog.Register(key, registration.ImplementationType!, facts);
        }

        options.Catalog.ValidateRegisteredSelections();
        Analysis = options.Catalog.Build(contracts.Children);
        var requirements = new List<BoundRequirement>();
        foreach (var rule in options.Requirements.Distinct())
        {
            var registration = installed.SingleOrDefault(r => r.ImplementationType == rule.Container);
            if (registration?.Descriptor.Structure is not { } structure || !registration.Descriptor.Slots.Any(slot => slot.Key == rule.Slot))
                throw new InvalidOperationException($"Unknown activity slot '{rule.Container.Name}.{rule.Slot}'.");
            if (!Definitions.Contains(rule.Definition))
                throw new InvalidOperationException($"Unregistered characteristic '{rule.Definition.Key}'.");
            var contract = RegisteredContracts.Contract(registration);
            requirements.Add(new(contract, ActivityCatalogStableIds.DefinitionId(contract.TypeKey)!, structure, rule));
        }
        Requirements = requirements.ToLookup(item => item.DefinitionId, StringComparer.Ordinal);
    }

    internal ExecutionAnalysis Analysis { get; }
    internal ILookup<string, BoundRequirement> Requirements { get; }
    public IReadOnlyList<BooleanCharacteristic> Definitions => Analysis.Definitions;
    public IReadOnlyList<RejectedDeclaration> Rejected => Analysis.Rejected;

    internal Task<Occurrence> ProjectAsync(ActivityNode root, CancellationToken cancellationToken) =>
        _projection.ReadBoundAsync(root, _contracts.Bind, cancellationToken);

    public async Task<Inspection> InspectAsync(ActivityNode root, CancellationToken cancellationToken = default) =>
        Analysis.Inspect(await ProjectAsync(root, cancellationToken));
}
