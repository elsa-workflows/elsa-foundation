using Elsa.AI.Core.Providers;
using Elsa.AI.Providers;

namespace Elsa.AI.Tests;

public sealed class AssistantProviderRegistryTests
{
    [Fact]
    public void No_provider_means_no_active_harness()
    {
        var registry = new DefaultAssistantProviderRegistry([]);

        Assert.Null(registry.Active);
    }

    [Fact]
    public void One_provider_is_the_active_harness()
    {
        var provider = new DeterministicAssistantProvider();
        var registry = new DefaultAssistantProviderRegistry([provider]);

        Assert.Same(provider, registry.Active);
    }

    [Fact]
    public void More_than_one_provider_fails_fast_with_both_ids()
    {
        var ex = Assert.Throws<AssistantHarnessConflictException>(() =>
            new DefaultAssistantProviderRegistry([new DeterministicAssistantProvider(), new DeterministicWorkflowAssistantProvider()]));

        Assert.Contains(DeterministicAssistantProvider.Id, ex.ProviderIds);
        Assert.Contains(DeterministicWorkflowAssistantProvider.Id, ex.ProviderIds);
        Assert.Contains("Enable exactly one", ex.Message);
    }
}
