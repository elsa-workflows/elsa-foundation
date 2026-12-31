using CShells.AspNetCore.Features;
using Elsa.Api.AspNetCore;
using Elsa.Api.Compatibility.Testing.Manifests;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Testing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretsApiContractTests
{
    private static readonly IReadOnlyDictionary<string, string> ExpectedPermissions =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GET /secrets"] = SecretsPermissions.Read,
            ["POST /secrets"] = SecretsPermissions.Write,
            ["GET /secrets/descriptors"] = SecretsPermissions.Read,
            ["POST /secrets/picker"] = SecretsPermissions.Read,
            ["DELETE /secrets/{param}"] = SecretsPermissions.Delete,
            ["GET /secrets/{param}"] = SecretsPermissions.Read,
            ["PUT /secrets/{param}"] = SecretsPermissions.Write,
            ["POST /secrets/{param}/revoke"] = SecretsPermissions.Delete,
            ["POST /secrets/{param}/rotate"] = SecretsPermissions.UpdateValue,
            ["POST /secrets/{param}/test"] = SecretsPermissions.Test
        };

    [Fact]
    public void Each_secret_route_requires_its_catalog_permission_and_has_the_expected_owner()
    {
        using var services = new ServiceCollection().AddRouting().AddElsaEndpoints().BuildServiceProvider();
        var routes = new TestEndpointRouteBuilder(services);
        IWebShellFeature feature = new SecretsApiFeature();
        feature.MapEndpoints(routes, null);

        var endpoints = routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/secrets", StringComparison.Ordinal) == true)
            .ToDictionary(RouteKey, StringComparer.Ordinal);
        Assert.Equal(ExpectedPermissions.Keys.Order(StringComparer.Ordinal), endpoints.Keys.Order(StringComparer.Ordinal));

        var catalog = new SecretsPermissionContributor().Contribute()
            .ToDictionary(permission => permission.Key, StringComparer.Ordinal);
        var codec = new PermissionPolicyCodec();
        Assert.All(ExpectedPermissions, expected =>
        {
            var metadata = endpoints[expected.Key].Metadata;
            var authorization = Assert.Single(metadata.GetOrderedMetadata<IAuthorizeData>());
            Assert.Null(metadata.GetMetadata<IAllowAnonymous>());
            var policy = codec.Parse(Assert.IsType<string>(authorization.Policy));
            Assert.Equal(PermissionPolicyParseStatus.Valid, policy.Status);
            var requirement = Assert.IsType<PermissionPolicyDescriptor>(policy.Descriptor);
            Assert.Equal(PermissionRequirementMode.Single, requirement.Mode);
            Assert.Equal(PermissionKey.Normalize(expected.Value), Assert.Single(requirement.Permissions));
            Assert.Equal(catalog[expected.Value].OwnerId, metadata.GetMetadata<EndpointOwnershipMetadata>()?.OwnerId);
            Assert.Equal(EndpointAuthoringModels.MinimalApi, metadata.GetMetadata<EndpointAuthoringMetadata>()?.Model);
        });
    }

    private static string RouteKey(RouteEndpoint endpoint)
    {
        var methods = Assert.Single(endpoint.Metadata.GetOrderedMetadata<HttpMethodMetadata>());
        var method = Assert.Single(methods.HttpMethods);
        var route = new NormalizedRoute(endpoint.RoutePattern.RawText!);
        return $"{method} {route.Value}";
    }
}
