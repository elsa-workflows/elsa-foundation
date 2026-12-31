using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using Contract = Elsa.Actors.Core;
using Declared = Elsa.Activities;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>A Test Run of one published installed activity runs exactly the selected version, or nothing (spec 221, #6608).</summary>
public sealed class InstalledActivityTestRunTests
{
    [Theory]
    [InlineData("""{"kind":"partner","contact":{"name":"Pat"}}""", """{"name":"Pat","kind":"partner","whole":{"kind":"partner","contact":{"name":"Pat"}}}""")]
    [InlineData("""{"kind":"partner","contact":{"name":null}}""", """{"name":null,"kind":"partner","whole":{"kind":"partner","contact":{"name":null}}}""")]
    [InlineData("""{"kind":"partner"}""", """{"kind":"partner","whole":{"kind":"partner"}}""")]
    [InlineData("null", """{"whole":null}""")]
    [InlineData(null, "{}")]
    public async Task The_result_holds_the_declared_outputs_the_activity_produced(string? result, string outputs)
    {
        using var host = new Host();

        var turn = await host.RunAsync(Published<Lookup>(result));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(outputs), turn.Output!["outputs"]), turn.Output.ToJsonString());
        Assert.Equal("Found", turn.Output["outcome"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("0.9.0", "runs Tests.Lookup 1.0.0, not the selected version 0.9.0")]
    [InlineData("1.0.0-rc.1", "runs Tests.Lookup 1.0.0, not the selected version 1.0.0-rc.1")]
    [InlineData("1.1.0", "runs Tests.Lookup 1.0.0, not the selected version 1.1.0")]
    public async Task Another_installed_version_never_stands_in_for_the_selected_one(string selected, string reason)
    {
        using var host = new Host();
        var executable = Published<Lookup>("{}", selected);

        Assert.Contains(reason, NativeExecutableMapper.InstalledActivityTestRefusal(executable, host.Registry), StringComparison.Ordinal);

        // A run that was accepted before the installation changed settles as faulted and never calls the activity.
        var turn = await host.RunAsync(executable);
        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(NativeExecutableMapper.InstalledActivityTestRefusedCode, turn.SubStatus);
        Assert.Equal(0, host.Calls);
    }

    /// <summary>The catalog leaves out the commit that a package version ends with (ADR 0107).</summary>
    [Fact]
    public async Task The_commit_in_the_version_of_a_package_does_not_make_it_another_version()
    {
        using var host = new Host();

        Assert.Equal(Contract.ActorStatus.Finished, (await host.RunAsync(Published<PackagedLookup>("{}"))).Status);
    }

    [Fact]
    public async Task An_accepted_run_settles_when_its_activity_was_uninstalled()
    {
        using var host = new Host();
        var executable = Published<Lookup>("{}");
        host.Registry = new EngineActivityRegistry([], []);

        Assert.Contains("Tests.Lookup is not installed", NativeExecutableMapper.InstalledActivityTestRefusal(executable, host.Registry), StringComparison.Ordinal);
        Assert.Equal(NativeExecutableMapper.InstalledActivityTestRefusedCode, (await host.RunAsync(executable)).SubStatus);
    }

    [Theory]
    [InlineData(typeof(SendsMail), Declared.SideEffectProfile.External)]
    [InlineData(typeof(WaitsForReply), Declared.SideEffectProfile.ReplaySafe)]
    // The published contract decides too: the same version, rebuilt, must not gain a permission it was not published with.
    [InlineData(typeof(Lookup), Declared.SideEffectProfile.External)]
    public void Only_a_replay_safe_activity_that_does_not_wait_runs_on_its_own(Type activity, Declared.SideEffectProfile published)
    {
        using var host = new Host();

        Assert.Contains("cannot run on its own", NativeExecutableMapper.InstalledActivityTestRefusal(
            Published(activity, null, "1.0.0", published), host.Registry), StringComparison.Ordinal);
    }

    private static WorkflowExecutable Published<T>(string? result, string version = "1.0.0") =>
        Published(typeof(T), result, version, Declared.SideEffectProfile.ReplaySafe);

    private static WorkflowExecutable Published(Type activity, string? result, string version, Declared.SideEffectProfile profile)
    {
        var alias = $"Tests.{activity.Name}";
        var payload = JsonSerializer.SerializeToElement(new { type = alias });
        var activation = new ActivityActivationRequirement(Declared.ActivityRegistry.CatalogConsumer, alias);
        var text = new ValueTypeDescriptor("String");
        var any = new ValueTypeDescriptor("Any");
        var contract = new ActivityContract(alias, version, activation.DescriptorKind, payload, [],
            new(any, false, ActivityValuePolicy.Default,
            [
                new("name", "contact.name", text, false, ActivityValuePolicy.Default),
                new("kind", "kind", text, false, ActivityValuePolicy.Default),
                new("whole", "$", any, false, ActivityValuePolicy.Default)
            ]), ["Found"], activation, sideEffectProfile: profile);
        var root = new ExecutableNode("activity", "activity", alias, version,
            new RuntimeActivityDescriptor(Declared.ActivityRegistry.CatalogConsumer, "1", payload),
            result is null ? new Dictionary<string, RuntimeInputBinding>()
                : new Dictionary<string, RuntimeInputBinding> { ["Json"] = Literal("Json", result, "String") },
            new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>(), activityContract: contract);
        var material = Executable(root);
        return new(material.Identity, root, material.CreatedAt,
            new Dictionary<string, string> { ["runtime.scope"] = IPublishedActivityTestRunReader.ExecutableScope },
            material.IncidentStrategy);
    }

    private sealed class Host : IDisposable
    {
        private readonly ServiceProvider _provider;

        public Host()
        {
            var services = new ServiceCollection();
            Declared.ActivityServiceCollectionExtensions.AddActivity<Lookup>(services);
            Declared.ActivityServiceCollectionExtensions.AddActivity<PackagedLookup>(services);
            Declared.ActivityServiceCollectionExtensions.AddActivity<SendsMail>(services);
            Declared.ActivityServiceCollectionExtensions.AddActivity<WaitsForReply>(services);
            _provider = services.BuildServiceProvider();
            Registry = new EngineActivityRegistry(_provider.GetServices<Declared.ActivityRegistration>(), []);
        }

        public EngineActivityRegistry Registry { get; set; }
        public int Calls { get; private set; }

        public async Task<NativeTurn> RunAsync(WorkflowExecutable executable)
        {
            var workflow = NativeExecutableMapper.MapForRun(executable, EngineHostCapabilities.All, definition: null, Registry);
            var invoker = new RegisteredLeafInvocation();
            var options = new FixtureNativeOptions
            {
                RunRegisteredLeaf = (call, token) =>
                {
                    Calls++;
                    return invoker.RunAsync(_provider, call, token);
                }
            };
            return await NativeTurn.StartAsync(new(new Native.WorkflowRegistry().Add(workflow), options), workflow, testScopeId: "test-run");
        }

        public void Dispose() => _provider.Dispose();
    }

    [Declared.Activity("Tests.Lookup"), Declared.Version("1.0.0"), Declared.ActivityOutcome("Found")]
    [Declared.ActivitySideEffectProfile(Declared.SideEffectProfile.ReplaySafe)]
    public class Lookup : Declared.Activity<JsonElement?>
    {
        [Declared.ActivityInput]
        public string? Json { get; set; }

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) =>
            ValueTask.FromResult(new Declared.ActivityTransition(Declared.ActivityTransitionKind.Complete,
                Json is null ? null : JsonSerializer.Deserialize<JsonElement>(Json), "Found"));
    }

    [Declared.Activity("Tests.PackagedLookup"), Declared.Version("1.0.0+c8281dae2c"), Declared.ActivityOutcome("Found")]
    [Declared.ActivitySideEffectProfile(Declared.SideEffectProfile.ReplaySafe)]
    public sealed class PackagedLookup : Lookup;

    [Declared.Activity("Tests.SendsMail"), Declared.Version("1.0.0")]
    public sealed class SendsMail : Declared.Activity<string>
    {
        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) => throw new NotSupportedException();
    }

    [Declared.Activity("Tests.WaitsForReply"), Declared.Version("1.0.0")]
    [Declared.ActivitySideEffectProfile(Declared.SideEffectProfile.ReplaySafe)]
    public sealed class WaitsForReply : Declared.StatefulActivity<string, string, string>
    {
        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context, string? start) => throw new NotSupportedException();
        protected override ValueTask<Declared.ActivityTransition> ResumeAsync(Declared.ActivityExecutionContext context, string state, string? payload) => throw new NotSupportedException();
    }
}
