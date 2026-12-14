using System.Text.Json;
using Elsa.Activities.Flowchart;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class RegisteredFlowchartTests
{
    [Theory]
    [InlineData(false, "dead")]
    [InlineData(true, "")]
    public async Task The_registered_flowchart_records_which_dead_arrival_the_join_consumes(bool omitDeadPaths, string expectedDead)
    {
        using var services = RegisteredParallelTests.Host.BuildServices(serviceCollection =>
            new ActivitiesFlowchartFeature().ConfigureServices(serviceCollection));
        var root = Node("diamond", Types.Flowchart, structure: Structure("elsa.flowchart.structure", new
        {
            startNodeId = "choose",
            connections = new[]
            {
                Edge("choose", "Done", "live"), Edge("choose", "Other", "dead"),
                Edge("live", "Done", "join"), Edge("dead", "Done", "join")
            },
            nodeMetadata = new Dictionary<string, object> { ["choose"] = new { policyKind = "decision" } }
        }), slots: [Slot("Flowchart.Activities", Line("choose"), Line("live"), Line("dead"), Line("join"))]);
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var workflow = NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            ConsoleOutput = TextWriter.Null,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>(),
                omitDeadPaths
                    ? (_, context) => Elsa.Activities.Testing.CompositeMutations.MutateFlowchart(
                        context, (int)Kernel.Graph.FlowchartFlaws.NoDeadPaths, false)
                    : null)
        });

        var turn = await NativeTurn.StartAsync(model, workflow);

        var join = Assert.Single(turn.Recorded, entry => entry.ValueKind == JsonValueKind.String &&
            entry.GetString()!.StartsWith("g|f|f1|diamond|join|", StringComparison.Ordinal));
        Assert.Equal(expectedDead, join.GetString()!.Split('|')[^1]);
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
    }

    private static object Edge(string from, string outcome, string to) =>
        new { source = new { nodeId = from, port = outcome }, target = new { nodeId = to } };

    private static Elsa.Workflows.Runtime.Core.Models.ExecutableNode Line(string id) =>
        WriteLine(id, Literal("text", id, "String"));
}
