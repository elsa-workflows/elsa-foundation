using Elsa.Api.Capabilities.Contracts;
using Elsa.Api.Capabilities.Models;
using Elsa3.Activities.Design.Import.Contracts;
using Elsa3.Activities.Design.Import.Endpoints;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa3.Activities.Design.Import;

internal sealed class Elsa3ImportApiCapabilitySource(IServiceProviderIsService services) : IApiCapabilitySource
{
    private static readonly ApiCapabilityDeclaration Declaration = new(
        "elsa.api.elsa3-import",
        1,
        [new ApiCapabilityLink("import-collections", ReusableActivityImportApi.CollectionsRoute)],
        ReusableActivityImportApi.OwnerId);

    public ValueTask<IReadOnlyCollection<ApiCapabilityDeclaration>> GetCapabilitiesAsync(
        CancellationToken cancellationToken = default)
    {
        var hasPersistence = services.IsService(typeof(IReusableActivityImportOperationStore))
            && services.IsService(typeof(IReusableActivityImportCommand));
        return ValueTask.FromResult<IReadOnlyCollection<ApiCapabilityDeclaration>>(hasPersistence ? [Declaration] : []);
    }
}
