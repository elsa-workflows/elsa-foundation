using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Core.Models;
using System.Text.Json.Serialization;

namespace Elsa.Activities.Design.Api.Commands;

internal sealed record CreateActivityUpgradePlan(
    IReadOnlyList<ActivityVersionReplacement> Replacements,
    IReadOnlyList<ActivityUpgradeRoot> Roots,
    bool IncludeTransitiveDependents = true,
    bool CreateDraftsForPublishedDependents = false);

internal sealed record ApplyActivityUpgradePlan(
    [property: JsonIgnore] string PlanId,
    string StageId,
    string IdempotencyKey);

internal sealed record RefreshActivityUpgradePlan(
    [property: JsonIgnore] string PlanId,
    IReadOnlyList<ActivityUpgradePublicationReceipt> Publications);
