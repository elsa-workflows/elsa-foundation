using System.Reflection;
using Elsa.Decisions.Core;
using Elsa.Decisions.Persistence.Core;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Decisions.Design.Tests;

public sealed class DecisionAdministrationTests
{
    [Fact]
    public async Task A_permission_preview_cannot_authorize_a_later_call()
    {
        await using var fixture = await Fixture.Create();
        var service = fixture.Service;
        var caller = fixture.Caller;
        var request = new SaveDecisionRequest("save", "Approval", Fixture.Xml);

        Assert.True(await service.Can.SaveAsync(caller, null, request));
        fixture.Policy.Denied.Add(DecisionPermissions.Manage);

        await Assert.ThrowsAsync<PermissionDeniedException>(() => service.SaveAsync(caller, null, request));
        Assert.False(await service.Can.SaveAsync(caller, null, request));
        Assert.Empty(await fixture.Reader.ListAssetsAsync(caller.TenantId));
    }

    [Fact]
    public async Task Cloning_rechecks_manage_access_before_saving_the_loaded_version()
    {
        await using var fixture = await Fixture.Create();
        var caller = fixture.Caller;
        var asset = await fixture.Service.SaveAsync(caller, null, new("create", "Approval", Fixture.Xml));
        var version = await fixture.Service.PublishAsync(caller, asset.Id, new("publish", asset.Revision));
        var current = await fixture.Service.GetAsync(caller, asset.Id);
        var services = new ServiceCollection().AddDecisions();
        services.AddSingleton(fixture.Reader);
        services.AddSingleton(fixture.Writer);
        services.AddDecisionsDesign().UseDecisionsAccessPolicy<RevokeManageAfterEntry>();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IDecisionAdministration>();

        var refusal = await Assert.ThrowsAsync<DecisionDesignException>(() =>
            service.CloneAsync(caller, asset.Id, new("clone", current.Revision, version.Id)));

        Assert.Equal("forbidden", refusal.Code);
        Assert.Null(await fixture.Reader.FindOperationAsync(new(caller.TenantId, caller.SubjectId, "clone")));
        Assert.Equal(current.Revision, (await fixture.Service.GetAsync(caller, asset.Id)).Revision);
    }

    [Fact]
    public void The_default_uses_one_policy_instance_for_entry_and_disclosure_in_each_scope()
    {
        var services = new ServiceCollection().AddDecisions();
        var resolutions = 0;
        services.AddTransient<IDecisionAccessPolicy>(_ =>
        {
            resolutions++;
            return new MutablePolicy();
        });
        services.AddDecisionsDesign();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        var service = first.ServiceProvider.GetRequiredService<IDecisionAdministration>();
        Assert.Same(service, first.ServiceProvider.GetRequiredService<IDecisionAdministration>());
        Assert.NotSame(service, second.ServiceProvider.GetRequiredService<IDecisionAdministration>());
        Assert.Equal(2, resolutions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_host_selects_one_implementation_per_scope_in_either_registration_order(bool selectFirst)
    {
        var services = new ServiceCollection().AddDecisions();
        var selections = 0;
        if (!selectFirst)
            services.AddDecisionsDesign();
        services.UseDecisionOperations(provider =>
        {
            selections++;
            return new DecisionDesignService(new UnavailableDecisionPersistence(), new UnavailableDecisionPersistence(),
                provider.GetRequiredService<IDecisionCompiler>(), provider.GetRequiredService<IDecisionEvaluator>(),
                provider.GetRequiredService<IDecisionAccessPolicy>(), new());
        });
        services.AddDecisionsDesign();
        Assert.Throws<InvalidOperationException>(() => services.UseDecisionOperations(_ => throw new NotSupportedException()));
        services.ValidateDecisionsDesign();
        Assert.Equal(0, selections);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var service = first.ServiceProvider.GetRequiredService<IDecisionAdministration>();
        Assert.IsType<ProtectedDecisionAdministration>(service);
        Assert.Same(service, first.ServiceProvider.GetRequiredService<IDecisionAdministration>());
        Assert.NotSame(service, second.ServiceProvider.GetRequiredService<IDecisionAdministration>());
        Assert.Equal(2, selections);
    }

    [Fact]
    public void The_selected_implementation_cannot_also_be_resolved_by_its_concrete_type()
    {
        var implementation = DispatchProxy.Create<IDecisionOperations, ProtectedDecisionOperationTests.RecordingProxy>();
        var concreteType = implementation.GetType();
        var services = new ServiceCollection().AddDecisionsDesign();
        services.AddScoped(concreteType, _ => implementation);
        services.UseDecisionOperations(provider => (IDecisionOperations)provider.GetRequiredService(concreteType));

        var error = Assert.Throws<InvalidOperationException>(() => services.ValidateDecisionsDesign());
        Assert.Contains(nameof(DecisionsDesignRegistration.UseDecisionOperations), error.Message);
    }

    [Theory]
    [InlineData(typeof(IDecisionOperations))]
    [InlineData(typeof(DecisionDesignService))]
    [InlineData(typeof(IHostOperations))]
    [InlineData(typeof(IDecisionAdministration))]
    public void A_direct_registration_cannot_bypass_the_protected_service(Type contract)
    {
        var services = new ServiceCollection().AddDecisionsDesign();
        services.RemoveAll(contract);
        services.AddScoped(contract, _ => throw new InvalidOperationException("Validation must not resolve this service."));

        var error = Assert.Throws<InvalidOperationException>(() => services.ValidateDecisionsDesign());
        Assert.Contains(nameof(DecisionsDesignRegistration.UseDecisionOperations), error.Message);
    }

    private interface IHostOperations : IDecisionOperations;

    private sealed class RevokeManageAfterEntry : IDecisionAccessPolicy
    {
        private bool _manageGranted = true;

        public ValueTask<bool> IsAllowedAsync(DecisionCaller caller, string permission, object? resource = null,
            CancellationToken cancellationToken = default)
        {
            if (permission != DecisionPermissions.Manage)
                return ValueTask.FromResult(true);

            var granted = _manageGranted;
            _manageGranted = false;
            return ValueTask.FromResult(granted);
        }
    }
}
