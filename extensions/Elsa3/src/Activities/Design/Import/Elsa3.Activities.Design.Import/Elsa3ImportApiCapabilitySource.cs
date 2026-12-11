using Elsa.Api.Capabilities.Contracts;
using Elsa.Api.Capabilities.Models;
using Elsa3.Activities.Design.Import.Contracts;
using Elsa3.Activities.Design.Import.Endpoints;
using Elsa3.Activities.Design.Import.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa3.Activities.Design.Import;

internal sealed class Elsa3ImportApiCapabilitySource(
    IServiceProvider services,
    ILogger<Elsa3ImportApiCapabilitySource> logger) : IApiCapabilitySource
{
    private static readonly ApiCapabilityDeclaration Declaration = new(
        "elsa.api.elsa3-import",
        1,
        [
            new ApiCapabilityLink("import-collections", ReusableActivityImportApi.CollectionsRoute),
            new ApiCapabilityLink("apply-drafts", ReusableActivityImportApi.ApplyDraftsRoute, templated: true)
        ],
        ReusableActivityImportApi.OwnerId);

    public ValueTask<IReadOnlyCollection<ApiCapabilityDeclaration>> GetCapabilitiesAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            // Custom operation services may provide draft support without using the default importer and store.
            var supportsDrafts = services.GetService<IReusableActivityImportOperationService>() switch
            {
                ReusableActivityImportOperationService builtIn => builtIn.SupportsDraftImport,
                IReusableActivityDraftImport => true,
                _ => false
            };
            return ValueTask.FromResult<IReadOnlyCollection<ApiCapabilityDeclaration>>(supportsDrafts ? [Declaration] : []);
        }
        catch (InvalidOperationException exception)
        {
            // A shell can compose the endpoint feature without its persistence. Keep discovery of its other APIs working.
            logger.LogWarning(exception, "Elsa 3 import is unavailable because the import operation service could not be resolved.");
            return ValueTask.FromResult<IReadOnlyCollection<ApiCapabilityDeclaration>>([]);
        }
    }
}
