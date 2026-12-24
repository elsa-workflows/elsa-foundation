using Elsa.Secrets.Management.Create;
using Elsa.Secrets.Management.Delete;
using Elsa.Secrets.Management.Descriptors;
using Elsa.Secrets.Management.Get;
using Elsa.Secrets.Management.List;
using Elsa.Secrets.Management.Revoke;
using Elsa.Secrets.Management.Rotate;
using Elsa.Secrets.Management.Test;
using Elsa.Secrets.Management.Update;
using Microsoft.AspNetCore.Routing;
using MinimalEndpoints;

namespace Elsa.Secrets;

public static class SecretsApi
{
    private const string OwnerId = "Elsa.Secrets.Api";

    public static void MapSecretsApi(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // Each operation keeps its own tenant gate, reads, writes and problem shapes, so the surface stays on the raw seam.
        var api = endpoints.MapEndpointGroup(OwnerId, SecretsJsonContext.WireContext, jsonContentType: "application/json");

        ListSecretsEndpoint.Map(api);
        CreateSecretEndpoint.Map(api);
        GetSecretDescriptorsEndpoint.Map(api);
        PickSecretsEndpoint.Map(api);
        GetSecretEndpoint.Map(api);
        UpdateSecretEndpoint.Map(api);
        DeleteSecretEndpoint.Map(api);
        RevokeSecretEndpoint.Map(api);
        RotateSecretEndpoint.Map(api);
        TestSecretEndpoint.Map(api);
    }
}
