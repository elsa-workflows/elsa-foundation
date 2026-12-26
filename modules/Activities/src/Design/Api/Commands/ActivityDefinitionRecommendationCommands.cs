using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Core.Models;
using System.Text.Json.Serialization;

namespace Elsa.Activities.Design.Api.Commands;

internal sealed record SetRecommendedReusableActivityVersion(
    [property: JsonIgnore] string DefinitionId,
    string? ExpectedDefinitionHeadVersionId,
    string? ExpectedRecommendedVersionId,
    string? RecommendedVersionId,
    ActivityDefinitionVersionLifecycle? ExpectedRecommendedVersionLifecycle,
    string Reason);
