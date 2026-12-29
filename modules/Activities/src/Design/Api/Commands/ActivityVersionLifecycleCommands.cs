using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Core.Models;
using System.Text.Json.Serialization;

namespace Elsa.Activities.Design.Api.Commands;

internal sealed record RetireReusableActivityVersion(
    [property: JsonIgnore] string VersionId,
    ActivityDefinitionVersionLifecycle ExpectedLifecycle,
    string Reason,
    ActivityRecommendationDecision? RecommendationDecision = null);

internal sealed record RestoreReusableActivityVersion(
    [property: JsonIgnore] string VersionId,
    ActivityDefinitionVersionLifecycle ExpectedLifecycle,
    string Reason);

internal sealed record RevokeReusableActivityVersion(
    [property: JsonIgnore] string VersionId,
    ActivityDefinitionVersionLifecycle ExpectedLifecycle,
    string Reason,
    ActivityRecommendationDecision? RecommendationDecision = null);
