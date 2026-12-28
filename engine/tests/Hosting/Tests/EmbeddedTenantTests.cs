using Elsa.Actors.Hosting;
using Elsa.Workflows.Engine.Testing;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class EmbeddedTenantTests
{
    [Fact]
    public void Actor_and_workflow_hosts_share_one_configured_tenant()
    {
        var scope = EmbeddedActorTenant.Bind("default");
        Assert.Same(scope, EmbeddedTenant.Bind("default"));
        Assert.False(scope.IsHostIsolated);
        Assert.Throws<InvalidOperationException>(() => EmbeddedTenant.Bind("other"));
        Assert.Throws<InvalidOperationException>(() => EmbeddedActorTenant.Bind("other"));
        Assert.Same(scope, EmbeddedActorTenant.Bind("default"));
    }

    [Fact]
    public void Isolation_requires_the_original_binding_and_separates_purposes()
    {
        var configured = EmbeddedTenant.Bind("default");
        var isolated = EmbeddedActorTenant.Isolate(configured, "workflow-test-run");
        Assert.True(isolated.IsHostIsolated);
        Assert.NotEqual(configured.Tenant, isolated.Tenant);
        Assert.Equal(isolated.Tenant, EmbeddedActorTenant.Isolate(configured, "workflow-test-run").Tenant);
        Assert.NotEqual(isolated.Tenant, EmbeddedActorTenant.Isolate(configured, "another-purpose").Tenant);

        var sameName = ContractScopes.Bind(configured.Tenant);
        Assert.Throws<InvalidOperationException>(() => EmbeddedActorTenant.Isolate(sameName, "workflow-test-run"));
        Assert.Throws<InvalidOperationException>(() => EmbeddedActorTenant.Isolate(isolated, "nested"));
        Assert.Throws<ArgumentException>(() => EmbeddedActorTenant.Isolate(configured, " "));
    }
}
