using Elsa.Foundation.Identity.Core.Authorization;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretsPermissionsTests
{
    [Fact]
    public void Permission_keys_are_stable()
    {
        Assert.Equal("secrets:read", SecretsPermissions.Read);
        Assert.Equal("secrets:write", SecretsPermissions.Write);
        Assert.Equal("secrets:update-value", SecretsPermissions.UpdateValue);
        Assert.Equal("secrets:delete", SecretsPermissions.Delete);
        Assert.Equal("secrets:test", SecretsPermissions.Test);
        Assert.Equal("secrets:use", SecretsPermissions.Use);
        Assert.Equal("secrets:import", SecretsPermissions.Import);
        Assert.Equal("secrets:export", SecretsPermissions.Export);
    }

    [Fact]
    public void The_catalog_lists_each_permission_once_with_its_owner_and_description()
    {
        IPermissionContributor contributor = new SecretsPermissionContributor();
        var permissions = contributor.Contribute().ToArray();

        Assert.Equal("Elsa.Secrets.Api", contributor.OwnerId);
        Assert.Equal("Elsa.Secrets.SecretsPermissionContributor", contributor.ContributorType);
        Assert.Equal(
            [
                SecretsPermissions.Read,
                SecretsPermissions.Write,
                SecretsPermissions.UpdateValue,
                SecretsPermissions.Delete,
                SecretsPermissions.Test,
                SecretsPermissions.Use,
                SecretsPermissions.Import,
                SecretsPermissions.Export
            ],
            permissions.Select(permission => permission.Key).ToArray());
        Assert.All(permissions, permission =>
        {
            Assert.Equal(contributor.OwnerId, permission.OwnerId);
            Assert.Equal(contributor.GetType().FullName, permission.ContributorType);
            Assert.NotEmpty(permission.DisplayName);
            Assert.NotEmpty(permission.Category);
            Assert.NotEmpty(permission.Description);
        });

        Assert.DoesNotContain(permissions, permission => permission.Key == PermissionKey.Wildcard);
    }
}
