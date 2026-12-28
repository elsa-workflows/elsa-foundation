using CShells.Lifecycle;
using Nuplane.Abstractions;
using Xunit;

namespace Elsa.Modularity.Tests;

public sealed class SharedNuplaneHostProfileDeliveryTests
{
    private static readonly ResolvedPackage Notes = new("Elsa.Samples.Nuplane.Notes", "1.1.0", "local-packages", "/packages/notes", DateTimeOffset.UnixEpoch, "feed");

    [Fact(DisplayName = "A package that changed while automatic reload was off reaches the catalog, and shells at the next change or explicit reload")]
    public async Task ChangeWhileOff_RefreshesTheCatalog_AndSwitchingOnReloadsAtTheNextChange()
    {
        using var host = NuplaneHostTestComposition.CreateAdapter("default");
        host.SetReloadOnPackageChange("false");

        await host.DispatchAsync(Changed());
        Assert.Equal((1, 0), (host.Catalog.Refreshes, host.Registry.Reloads));

        host.SetReloadOnPackageChange("true");
        Assert.Equal((1, 0), (host.Catalog.Refreshes, host.Registry.Reloads));
        await host.DispatchAsync(Unchanged());
        Assert.Equal((1, 0), (host.Catalog.Refreshes, host.Registry.Reloads));

        await host.DispatchAsync(Changed());
        Assert.Equal((2, 1), (host.Catalog.Refreshes, host.Registry.Reloads));
    }

    [Fact(DisplayName = "A host retries retained failed reload work after automatic reload is re-enabled without rescanning")]
    public async Task FailedReload_AutoReloadPause_RetriesWithoutCatalogRefresh()
    {
        using var host = NuplaneHostTestComposition.CreateAdapter("default");
        host.Registry.Results = [new ReloadResult("default", null, null, new InvalidOperationException("activation failed"))];

        await host.DispatchAsync(Changed());
        Assert.Equal((1, 1), (host.Catalog.Refreshes, host.Registry.Reloads));

        host.SetReloadOnPackageChange("false");
        host.Registry.Results = [new ReloadResult("default", null, null, null)];
        await host.DispatchAsync(Unchanged());
        Assert.Equal((1, 1), (host.Catalog.Refreshes, host.Registry.Reloads));

        host.SetReloadOnPackageChange("true");
        await host.DispatchAsync(Unchanged());
        Assert.Equal((1, 2), (host.Catalog.Refreshes, host.Registry.Reloads));
    }

    [Fact(DisplayName = "An in-flight delivery uses its captured profile and later deliveries see reloaded configuration")]
    public async Task ProfileReload_DuringBlockedRefresh_AppliesToTheNextDelivery()
    {
        using var host = NuplaneHostTestComposition.CreateAdapter("default");

        var gate = host.Catalog.BlockNextRefresh();
        var dispatch = host.DispatchAsync(Changed());
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            host.SetReloadOnPackageChange("false");
        }
        finally
        {
            gate.Release.TrySetResult();
            await dispatch.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Equal(1, host.Catalog.Refreshes);
        Assert.Equal(1, host.Registry.Reloads);

        await host.DispatchAsync(Changed());
        Assert.Equal(2, host.Catalog.Refreshes);
        Assert.Equal(1, host.Registry.Reloads);
    }

    private static PackageChangeSet Unchanged() => new([], [], [], "profile-cycle", DateTimeOffset.UnixEpoch);

    private static PackageChangeSet Changed() => new([], [Notes], [], "profile-cycle", DateTimeOffset.UnixEpoch);
}
