using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Requests;

namespace Elsa.Activities.Design.Api.Contracts;

/// <summary>
/// Lists the activities that the designer offers. A host replaces it to offer a different catalog; the default
/// <c>IActivityAuthoringCatalog</c>, which other modules read, follows the replacement.
/// </summary>
public interface IActivityAuthoringCatalogReader
{
    Task<ActivityAuthoringCatalogView> ListAsync(ListActivityAuthoringCatalog request, CancellationToken cancellationToken);
}
