using Elsa.Workflows.Engine.Serving;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Activities.Primitives;
using Elsa.Primitives.Models;
using Elsa.Activities.Sequence;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using InstalledWriteLine = Elsa.Activities.Primitives.Activities.WriteLine;
using InstalledWriteLines = Elsa.Activities.Primitives.Activities.WriteLines;

using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

// The installed activity writes to the process console. Restore it before another test can use it.
[Collection(nameof(WriteLineConsoleCollection))]
public sealed class WriteLineBoundInputExecutionTests
{
    [Theory]
    [InlineData(typeof(InstalledWriteLine), Types.WriteLine, "text", "Text")]
    [InlineData(typeof(InstalledWriteLines), Types.WriteLines, "Lines", "Lines")]
    public void Console_leaves_keep_the_exact_direct_class_and_authored_inputs(Type type, string key, string inputKey, string member)
    {
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        using var fresh = provider.CreateScope();
        var installed = scope.ServiceProvider;
        var registration = Assert.Single(installed.GetRequiredService<IActivityRegistry>().All, candidate => candidate.Descriptor.Type == key);
        Assert.Contains(registration, installed.GetServices<ActivityRegistration>());
        Assert.NotSame(registration, fresh.ServiceProvider.GetRequiredService<IActivityRegistry>().Find(key, registration.Descriptor.Version));
        Assert.Equal(type, registration.ImplementationType);
        Assert.Equal(type, registration.ImplementationType);
        Assert.Equal(type, registration.Create(installed).GetType());
        Assert.Null(registration.Unavailable);
        Assert.Equal(ActivityKind.Leaf, registration.Descriptor.Kind);
        Assert.Equal(Elsa.Activities.SideEffectProfile.ReplaySafe, registration.Descriptor.SideEffects);
        Assert.Equal(TypeAliasConvention.CanonicalAlias(typeof(ActivityUnit)), registration.Descriptor.Result!.Type);
        var input = Assert.Single(registration.Descriptor.Inputs);
        Assert.Equal(inputKey, input.Key);
        Assert.False(input.Required);
        Assert.True(input.IsNullable);
        Assert.Null(input.DefaultValue);
        Assert.Null(input.DefaultSyntax);
        Assert.Equal(Elsa.Activities.SecretBindingRefusalReason.EchoedToOutput, input.SecretBindingRefusal);
        Assert.Equal(type.GetProperty(member), registration.FindInputMember(inputKey));
    }

    /// <summary>The contributor exercise in docs/contributing/backend-source-edit.md edits this test.</summary>
    [Fact]
    public async Task WriteLine_writes_its_text()
    {
        var (output, _) = await RunAsync(WriteLine("line", Literal("text", "Hello World!", "String")));

        Assert.Equal("Hello World!", output.Trim());
    }

    [Fact]
    public async Task Installed_console_activities_write_bound_lines_and_return_unit_results()
    {
        var (output, turn) = await RunAsync(
            WriteLine("line", Literal("text", "Hello World!", "String")),
            Node("lines", Types.WriteLines, [Literal("Lines", new object?[] { "next", 42, true, null, "last" })]),
            WriteLine("null-text", Literal("text", null, "String")),
            Node("omitted-text", Types.WriteLine),
            Node("omitted-lines", Types.WriteLines),
            SetOutput("first-result", "first", Result("Value", "line", "$result")),
            SetOutput("second-result", "second", Result("Value", "lines", "$result")));

        Assert.Empty(Assert.IsType<JsonObject>(turn.Output!["first"]));
        Assert.Empty(Assert.IsType<JsonObject>(turn.Output!["second"]));
        string[] expected = ["Hello World!", "next", "42", "true", "", "last", "", ""];
        Assert.Equal(string.Join(Environment.NewLine, expected) + Environment.NewLine, output);
    }

    private static async Task<(string Output, NativeTurn Turn)> RunAsync(params ExecutableNode[] steps)
    {
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        new ActivitiesSequenceFeature().ConfigureServices(services);
        services.AddActivityRegistry();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<IActivityRegistry>();
        var workflow = NativeExecutableMapper.Map(Executable(Sequence("root", steps)), KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var invoker = new RegisteredLeafInvocation();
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
            return (writer.ToString(), turn);
        }
        finally
        {
            Console.SetOut(originalOutput);
        }
    }
}

[CollectionDefinition(nameof(WriteLineConsoleCollection), DisableParallelization = true)]
public sealed class WriteLineConsoleCollection;
