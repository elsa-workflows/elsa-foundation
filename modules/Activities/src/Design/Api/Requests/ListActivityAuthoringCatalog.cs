using Elsa.Activities.Design.Api.Models;

namespace Elsa.Activities.Design.Api.Requests;

public enum ActivityCatalogAvailability
{
    Addable,
    All
}

public sealed record ListActivityAuthoringCatalog(
    ActivityCatalogAvailability Availability = ActivityCatalogAvailability.Addable);
