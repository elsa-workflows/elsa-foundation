using Elsa.Activities.Design.Api.Models;

namespace Elsa.Activities.Design.Api.Requests;

internal sealed record ListRecommendedActivityDefinitions(int Offset = 0, int Limit = 25);
