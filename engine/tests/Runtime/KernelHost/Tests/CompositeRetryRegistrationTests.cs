using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Activities = Elsa.Activities;
using If = Elsa.Activities.If.Activities.If;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class CompositeRetryRegistrationTests
{
    [Theory]
    [InlineData("Elsa.If", true, false)]
    [InlineData("Elsa.Switch", true, false)]
    [InlineData("Elsa.For", true, false)]
    [InlineData("Elsa.ForEach", true, false)]
    [InlineData("Elsa.While", true, true)]
    [InlineData("Elsa.Do", false, true)]
    [InlineData("Elsa.Parallel", false, false)]
    public void Stock_control_flow_registrations_carry_only_the_module_declared_boundaries(string key, bool start, bool completion)
    {
        using var services = RegisteredParallelTests.Host.BuildServices();
        var catalog = services.GetRequiredService<Activities.IActivityRegistry>();
        var registration = Assert.Single(catalog.All, item => item.Descriptor.Type == key);
        Assert.Same(registration, catalog.Find(key, registration.Descriptor.Version));
        Assert.Equal((start, completion), registration.CompositeInputRetry);
    }

    [Fact]
    public void A_source_cannot_borrow_facts_by_descriptor_or_returning_the_same_implementation()
    {
        using var services = RegisteredParallelTests.Host.BuildServices();
        var stock = Assert.Single(services.GetRequiredService<Activities.IActivityRegistry>().All,
            item => item.Descriptor.Type == "Elsa.If");
        var descriptor = stock.Descriptor with { Type = "Tests.SameDescriptor", Version = "1.0.0" };
        var classBacked = new Activities.ActivityRegistration(typeof(If), descriptor, _ => new If());
        var opaque = new Activities.ActivityRegistration(descriptor, _ => new If());
        var compatible = new Activities.ActivityRegistration(descriptor with { Version = "1.1.0" }, _ => new OpaqueComposite());

        var markedRegistry = new Activities.ActivityRegistry([], [new Source(classBacked)]);
        var separateRegistry = new Activities.ActivityRegistry([], [new Source(opaque)]);
        var compatibleRegistry = new Activities.ActivityRegistry([classBacked], [new Source(compatible)]);

        Assert.Same(classBacked, markedRegistry.Find(descriptor.Type, "1.0.0"));
        Assert.Same(opaque, separateRegistry.Find(descriptor.Type, "1.0.0"));
        Assert.Same(compatible, compatibleRegistry.Find(descriptor.Type, "1.0.0"));
        Assert.Same(descriptor, opaque.Descriptor);
        Assert.Equal((true, false), classBacked.CompositeInputRetry);
        Assert.Equal((false, false), opaque.CompositeInputRetry);
        Assert.Equal((false, false), compatible.CompositeInputRetry);
        Assert.IsType<If>(opaque.Create(services));
    }

    [Fact]
    public void A_class_backed_registration_with_retry_boundaries_requires_its_declared_implementation()
    {
        using var services = RegisteredParallelTests.Host.BuildServices();
        var stock = Assert.Single(services.GetRequiredService<Activities.IActivityRegistry>().All,
            item => item.Descriptor.Type == "Elsa.If");
        var substituted = new Activities.ActivityRegistration(typeof(If), stock.Descriptor, _ => new OpaqueComposite());

        var error = Assert.Throws<InvalidOperationException>(() => substituted.Create(services));
        Assert.Contains("did not create its declared implementation", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Reading_registration_facts_and_catalog_descriptors_does_not_activate_the_class()
    {
        using var stockServices = RegisteredParallelTests.Host.BuildServices();
        var stock = Assert.Single(stockServices.GetRequiredService<Activities.IActivityRegistry>().All,
            item => item.Descriptor.Type == "Elsa.If");
        var declaration = new Activities.ActivityRegistration(typeof(If), stock.Descriptor,
            _ => throw new InvalidOperationException("Catalog enumeration must not activate this factory."));

        var collection = new ServiceCollection();
        Activities.ActivityServiceCollectionExtensions.AddActivity<CatalogOnlyComposite>(collection);
        collection.AddScoped(_ => declaration);
        using var services = collection.BuildServiceProvider();
        using var scope = services.CreateScope();

        var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var entries = registry.All;
        var marked = Assert.Single(entries, item => item.Descriptor.Type == "Elsa.If");
        var unmarked = Assert.Single(entries, item => item.Descriptor.Type == "Tests.CatalogOnly");
        Assert.Same(declaration, marked);
        Assert.Equal((true, false), marked.CompositeInputRetry);
        Assert.Equal((false, false), unmarked.CompositeInputRetry);
        Assert.DoesNotContain("CompositeInputRetry", JsonSerializer.Serialize(marked.Descriptor), StringComparison.Ordinal);

        // The third-party factory is reached only by execution, never registration or catalog enumeration.
        Assert.Throws<InvalidOperationException>(() => unmarked.Create(scope.ServiceProvider));
    }

    private sealed class Source(Activities.ActivityRegistration registration) : Activities.IActivitySource
    {
        public IEnumerable<Activities.ActivityRegistration> Activities() => [registration];
    }

    [Activities.Activity("Tests.CatalogOnly")]
    public sealed class CatalogOnlyComposite : OpaqueComposite
    {
        public CatalogOnlyComposite() => throw new InvalidOperationException("No catalog activation.");
    }

    public class OpaqueComposite : Activities.CompositeActivity
    {
        public override void Execute(Activities.CompositeContext context) => context.Complete();
        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) => context.Complete();
    }

}
