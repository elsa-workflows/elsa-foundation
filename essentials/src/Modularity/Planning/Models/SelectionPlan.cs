using System.Collections.Immutable;

namespace Elsa.Modularity.Planning.Models;

public sealed record SelectionReason(
    string FeatureId,
    string Action,
    string SourceKind,
    string SourceId,
    string? SourceVersion,
    string Rationale);

public sealed record SelectionFinding(
    string Code,
    string Severity,
    string? FeatureId,
    string? DependencyId,
    string EvidenceSource,
    string Explanation);

public sealed record DependencyEvidence(
    string FeatureId,
    string DependencyId,
    string Mode,
    string EvidenceKind,
    bool TargetSelected)
{
    public string EvidenceSource { get; init; } = string.Empty;
}

public sealed record SelectionPlan(
    CatalogPin Catalog,
    string? InventoryId,
    string? TargetId,
    DateTimeOffset? InventoryObservedAt,
    ImmutableArray<string> SelectedFeatureIds,
    ImmutableArray<SelectionReason> Reasons,
    ImmutableArray<SelectionFinding> Findings,
    ImmutableArray<FeatureLock> ObservedLocks,
    AcceptedSelection Accepted,
    PersistenceEvidence Persistence)
{
    public ImmutableArray<DependencyEvidence> DependencyEvidence { get; init; } = [];
}
