using Elsa.Activities.Design.Core.Models;

namespace Elsa.Activities.Design.Api.Models;

internal sealed record ActivityDefinitionReferenceView(
    string Kind,
    string DefinitionId,
    string? VersionId,
    string? Version,
    string? DraftId,
    long? Revision,
    string? TemplateHash,
    string? TenantId,
    string? Lifecycle);

internal sealed record ActivityDependencyQueryView(
    string Direction,
    bool Transitive,
    IReadOnlyList<string> Include);

internal sealed record ActivityDependencyConsistencyView(
    string Kind,
    bool IsAuthoritative,
    long? AsOfSequence,
    DateTimeOffset? AsOf,
    string? RebuildId);

internal sealed record ActivityDependencyOccurrenceView(
    string OccurrenceId,
    IReadOnlyList<ActivityNodeOrigin> NodeOrigin);

internal sealed record ActivityDependencyItemView(
    string RelationshipId,
    ActivityDefinitionReferenceView Owner,
    ActivityDefinitionReferenceView Dependency,
    ActivityDependencyOccurrenceView Occurrence,
    bool IsDirect,
    int Depth,
    IReadOnlyList<ActivityDefinitionReferenceView> Path,
    IReadOnlyList<ActivityContractMemberUsage> MemberUsage);

internal sealed record ActivityDependencyPageView(
    ActivityDefinitionReferenceView Root,
    ActivityDependencyQueryView Query,
    ActivityDependencyConsistencyView Consistency,
    IReadOnlyList<ActivityDependencyItemView> Items,
    string? NextCursor);
