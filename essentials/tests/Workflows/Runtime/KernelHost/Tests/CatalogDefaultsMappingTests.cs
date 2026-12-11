using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// Spec 1256 FR-010: the catalog now fills in HTTP Endpoint's Start new workflows (off) and Supported methods (GET). A node
/// that carries those defaults maps as a node published before, without them: both wait for GET.
/// </summary>
public sealed class CatalogDefaultsMappingTests
{
    [Fact]
    public void An_http_endpoint_with_the_catalogs_defaults_maps_as_one_without_them()
    {
        var withDefaults = NativeExecutableMapper.Map(Executable(Node("in", Types.HttpEndpoint,
            [Literal("Path", "orders", "String"), Literal("SupportedMethods", new[] { "GET" }), Literal("CanStartWorkflow", false, "Boolean")])));
        var without = NativeExecutableMapper.Map(Executable(Node("in", Types.HttpEndpoint, [Literal("Path", "orders", "String")])));

        Assert.Equal(Inputs(without.Root), Inputs(withDefaults.Root));
        Assert.Equal("GET", Assert.IsType<Native.LiteralBinding>(withDefaults.Root.Inputs["Method"]).Value!.GetValue<string>());
        Assert.False(Assert.IsType<Native.LiteralBinding>(withDefaults.Root.Inputs[Native.NativeStartTriggers.Input]).Value!.GetValue<bool>());
    }

    private static IEnumerable<(string, string)> Inputs(Native.Node node) =>
        node.Inputs.OrderBy(input => input.Key, StringComparer.Ordinal)
            .Select(input => (input.Key, Assert.IsType<Native.LiteralBinding>(input.Value).Value!.ToJsonString()));
}
