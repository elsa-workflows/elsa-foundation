using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Activities.Primitives;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Activities.Sequence;
using Kernel.Foundation.Contracts;
using Kernel.Native;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using InstalledWriteLine = Elsa.Activities.Primitives.Activities.WriteLine;
using InstalledWriteLines = Elsa.Activities.Primitives.Activities.WriteLines;

using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

// The installed activity writes to the process console. Restore it before another test can use it.
[Collection(nameof(WriteLineConsoleCollection))]
public sealed class WriteLineBoundInputExecutionTests
{
    [Theory]
    [InlineData(typeof(InstalledWriteLine), Types.WriteLine, "text", "Text", true)]
    [InlineData(typeof(InstalledWriteLines), Types.WriteLines, "Lines", "Lines", false)]
    public void Console_leaves_keep_the_exact_direct_class_and_authored_inputs(Type type, string key, string inputKey, string member, bool required)
    {
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        using var fresh = provider.CreateScope();
        var installed = scope.ServiceProvider;
        var registration = Assert.Single(installed.GetRequiredService<IActivityRegistry>().All, candidate => candidate.Descriptor.Type == key);
        Assert.DoesNotContain(installed.GetServices<RuntimeActivityRegistration>(), item => item.ActivityType == type);
        Assert.Contains(registration, installed.GetServices<ActivityRegistration>());
        Assert.NotSame(registration, fresh.ServiceProvider.GetRequiredService<IActivityRegistry>().Find(key, registration.Descriptor.Version));
        Assert.Equal(type, registration.ImplementationType);
        Assert.Equal(type, registration.BindingImplementationType);
        Assert.Equal(type, registration.Create(installed).GetType());
        Assert.True(registration.FactoryBindsDeclaredImplementation);
        Assert.Null(registration.Unavailable);
        Assert.Equal(ActivityKind.Leaf, registration.Descriptor.Kind);
        Assert.Equal(Elsa.Activities.SideEffectProfile.ReplaySafe, registration.Descriptor.SideEffects);
        Assert.Equal(TypeAliasConvention.CanonicalAlias(typeof(ActivityUnit)), registration.Descriptor.Result!.Type);
        var input = Assert.Single(registration.Descriptor.Inputs);
        Assert.Equal(inputKey, input.Key);
        Assert.Equal(required, input.Required);
        Assert.True(input.IsNullable);
        Assert.Null(input.DefaultValue);
        Assert.Null(input.DefaultSyntax);
        Assert.Equal(Elsa.Activities.SecretBindingRefusalReason.EchoedToOutput, input.SecretBindingRefusal);
        Assert.Equal(type.GetProperty(member), registration.FindInputMember(inputKey));
    }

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
        var nullText = WriteLine("null-text", Literal("text", null, "String"));
        var omitted = Node("omitted-lines", Types.WriteLines);
        var root = Sequence("root", line, lines, nullText, omitted,
            SetOutput("first-result", "first", Result("Value", "line", "$result")),
            SetOutput("second-result", "second", Result("Value", "lines", "$result")));
        var workflow = NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, definition: null, activityRegistry: registry);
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
            Assert.Empty(Assert.IsType<JsonObject>(turn.Output!["first"]));
            Assert.Empty(Assert.IsType<JsonObject>(turn.Output!["second"]));
        }
        finally
        {
            Console.SetOut(originalOutput);
        }

        string[] expected = ["Hello World!", "next", "42", "true", "", "last", ""];
        Assert.Equal(string.Join(Environment.NewLine, expected) + Environment.NewLine, writer.ToString());
    }
}

[CollectionDefinition(nameof(WriteLineConsoleCollection), DisableParallelization = true)]
public sealed class WriteLineConsoleCollection;
