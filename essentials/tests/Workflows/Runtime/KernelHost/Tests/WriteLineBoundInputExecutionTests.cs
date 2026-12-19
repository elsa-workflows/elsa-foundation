using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Activities.Primitives;
using Elsa.Activities.Sequence;
using Kernel.Foundation.Contracts;
using Kernel.Native;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

// The installed activity writes to the process console. Restore it before another test can use it.
[Collection(nameof(WriteLineConsoleCollection))]
public sealed class WriteLineBoundInputExecutionTests
{
    [Fact]
    public async Task Installed_console_activities_write_bound_lines_and_return_unit_results()
    {
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        new ActivitiesSequenceFeature().ConfigureServices(services);
        services.AddActivitySource<LegacyActivitySource>();
        services.AddActivityRegistry();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<IActivityRegistry>();
        var line = WriteLine("line", Literal("text", "Hello World!", "String"));
        var lines = Node("lines", Types.WriteLines, [Literal("Lines", new object?[] { "next", 42, true, null, "last" })]);
        var root = Sequence("root", line, lines,
            SetOutput("first-result", "first", Result("Value", "line", "$result")),
            SetOutput("second-result", "second", Result("Value", "lines", "$result")));
        var workflow = NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var invoker = new RegisteredLeafInvocation(null);
        var options = new NativeExecutionOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token),
            HostedComposites = new InstalledComposites(provider.GetRequiredService<IServiceScopeFactory>())
        };
        using var writer = new StringWriter();

        var originalOutput = Console.Out;
        try
        {
            Console.SetOut(writer);
            var turn = await NativeTurn.StartAsync(workflow, options);
            Assert.Equal(ActorStatus.Finished, turn.Status);
            Assert.Empty(Assert.IsType<JsonObject>(turn.Output!["first"]));
            Assert.Empty(Assert.IsType<JsonObject>(turn.Output!["second"]));
        }
        finally
        {
            Console.SetOut(originalOutput);
        }

        string[] expected = ["Hello World!", "next", "42", "true", "", "last"];
        Assert.Equal(string.Join(Environment.NewLine, expected) + Environment.NewLine, writer.ToString());
    }
}

[CollectionDefinition(nameof(WriteLineConsoleCollection), DisableParallelization = true)]
public sealed class WriteLineConsoleCollection;
