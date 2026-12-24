using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.DispatchWorkflow.Design;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelApi;
using Kernel.Foundation.Contracts;
using Kernel.Native;
using Kernel.WorkflowActor;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using ForActivity = Elsa.Activities.For.Activities.For;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class KernelRecoveryIterationPathsTests
{
    private const string Bulk = "Elsa.BulkDispatchWorkflows";
    private const string BulkVersion = "1.1.0";
    private const string ForEach = "Elsa.ForEach";
    private const string Sentinel = "private-iteration-item";

    [Fact]
    public void The_committed_path_is_outer_first_and_independent_of_retry_selection()
    {
        using var services = Open();
        var run = NestedRun();
        var state = Nested();
        var first = new KernelParkRecovery.ActivityRetry("leaf", "f4", "first", "token-1");
        var paths = new KernelRecoveryIterationPaths(services);
        var selected = Assert.Single(paths.Project(run, state, [first]));
        Assert.Equal([new RecoveryIterationPosition("outer", 1), new RecoveryIterationPosition("loop", 2)], selected.IterationPath);
        Assert.Equal("token-1", selected.Token);

        var leaf = state.Frames["f4"];
        state.Frames.Remove("f4");
        leaf.Id = "retry-17";
        state.Frames[leaf.Id] = leaf;
        var replacement = first with { ActivityExecutionId = leaf.Id, IncidentId = "second", Token = "token-2" };
        var checkpoint = JsonSerializer.Deserialize<NativeState>(JsonSerializer.SerializeToElement(state))!;
        var changed = Assert.Single(paths.Project(run, checkpoint, [replacement]));
        Assert.Equal(selected.IterationPath, changed.IterationPath);
        Assert.Equal(replacement with { IterationPath = changed.IterationPath }, changed);
        var serialized = JsonSerializer.Serialize(changed, JsonSerializerOptions.Web);
        Assert.Contains("\"iterationPath\"", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(Sentinel, serialized, StringComparison.Ordinal);
    }

    [Fact]
    public void The_same_inner_Bulk_position_under_two_outer_items_remains_distinct()
    {
        using var services = Open();
        var leaf = Node("leaf", Types.Event);
        var transparent = Node("transparent", Types.If, slots: [Slot("branch", leaf)]);
        var inner = Node("inner", Bulk, version: BulkVersion, slots: [Slot("routed", transparent)]);
        var run = Run(ExecutableOf("nested-bulk", "definition", Node("outer", Bulk, version: BulkVersion, slots: [Slot("routed", inner)])));
        var state = new NativeState { Frames = new() };
        state.Frames["root"] = new() { Id = "root", Node = "outer", State = BulkState("inner", [], [0, 1]) };
        var retries = new List<KernelParkRecovery.ActivityRetry>();
        for (var index = 0; index < 2; index++)
        {
            var innerId = $"inner-{index}";
            var passId = $"pass-{index}";
            var leafId = $"leaf-{index}";
            state.Frames[innerId] = new()
            {
                Id = innerId, Node = "inner", Parent = "root", Tag = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                State = BulkState("transparent", [0], [1]),
                Scope = new() { [IterationVariableNames.Store("outer", "currentIndex")] = JsonValue.Create(index) }
            };
            state.Frames[passId] = new()
            {
                Id = passId, Node = "transparent", Parent = innerId, Tag = "1",
                Scope = new() { [IterationVariableNames.Store("inner", "currentIndex")] = JsonValue.Create(1) }
            };
            state.Frames[leafId] = new() { Id = leafId, Node = "leaf", Parent = passId };
            retries.Add(new("leaf", leafId, $"incident-{index}", $"token-{index}"));
        }

        retries.Reverse();
        var paths = new KernelRecoveryIterationPaths(services).Project(run, state, [.. retries]);
        Assert.Equal(["token-1", "token-0"], paths.Select(path => path.Token));
        Assert.Equal([new RecoveryIterationPosition("outer", 1), new RecoveryIterationPosition("inner", 1)], paths[0].IterationPath);
        Assert.Equal([new RecoveryIterationPosition("outer", 0), new RecoveryIterationPosition("inner", 1)], paths[1].IterationPath);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1L)]
    [InlineData(4294967296L)]
    public void Unknown_or_malformed_For_ordinal_omits_only_that_segment(long? ordinal)
    {
        using var services = Open();
        var state = Nested();
        state.Frames["f2"].State = Range(ordinal);
        var result = Project(services, NestedRun(), state);
        Assert.Equal([new RecoveryIterationPosition("outer", 1)], result.IterationPath);
    }

    [Fact]
    public void An_ended_or_mismatched_Bulk_pass_never_adds_a_position()
    {
        using var services = Open();
        var state = Nested();
        state.Frames["f1"].State!["state"]!["passes"]!["ended"] = JsonNode.Parse("[0,1]");
        Assert.Equal([new RecoveryIterationPosition("loop", 2)], Project(services, NestedRun(), state).IterationPath);

        state = Nested();
        state.Frames["f2"].Scope![IterationVariableNames.Store("outer", "currentIndex")] = JsonValue.Create(0);
        Assert.Equal([new RecoveryIterationPosition("loop", 2)], Project(services, NestedRun(), state).IterationPath);
    }

    [Theory]
    [InlineData("wrong-material")]
    [InlineData("no-material")]
    [InlineData("missing-frame")]
    [InlineData("cycle")]
    public void Unverified_material_or_ancestry_preserves_the_existing_retry_row(string failure)
    {
        using var services = Open();
        var run = NestedRun(failure);
        var state = Nested();
        if (failure == "missing-frame") state.Frames.Remove("f1");
        if (failure == "cycle") state.Frames["f1"].Parent = "f2";
        var row = Project(services, run, state);
        Assert.Null(row.IterationPath);
        Assert.Equal("selection", row.Token);
        Assert.DoesNotContain("iterationPath", JsonSerializer.Serialize(row, JsonSerializerOptions.Web), StringComparison.Ordinal);
    }

    [Fact]
    public void A_build_stamp_does_not_change_the_pinned_loop_version()
    {
        using var services = Open();
        var result = Project(services, NestedRun(loopVersion: $"{BuiltInVersion}+published.42"), Nested());
        Assert.Equal([new RecoveryIterationPosition("outer", 1), new RecoveryIterationPosition("loop", 2)], result.IterationPath);
        Assert.Equal("selection", result.Token);
    }

    [Fact]
    public void A_compatible_release_cannot_supply_a_prerelease_projection()
    {
        using var services = Open();
        var pin = $"{BuiltInVersion.Split('.')[0]}.0.0-0";
        Assert.NotNull(services.GetRequiredService<Elsa.Activities.IActivityRegistry>().Find(Types.For, pin));
        var result = Project(services, NestedRun(loopVersion: pin), Nested());
        Assert.Equal([new RecoveryIterationPosition("outer", 1)], result.IterationPath);
    }

    [Fact]
    public void A_different_installed_version_cannot_supply_the_missing_pinned_loop_projection()
    {
        using var services = Open();
        var result = Project(services, NestedRun(loopVersion: $"{BuiltInVersion}.1"), Nested());
        Assert.Equal([new RecoveryIterationPosition("outer", 1)], result.IterationPath);
    }

    [Theory]
    [InlineData(ForEach, 1, "1")]
    [InlineData("Elsa.While", 1, "2")]
    [InlineData("Elsa.Do", 0, "1")]
    public void Modules_prove_the_number_from_own_state_instead_of_the_label(string type, long expected, string tag)
    {
        using var services = Open();
        var executable = ExecutableOf("fixture", "definition", Node("loop", type, slots: [Slot("body", Node("leaf", Types.Event))]));
        var stored = type == ForEach
            ? State(new { body = "leaf", index = 1, items = new[] { Sentinel, Sentinel }, hidesIndex = true })
            : State(new { body = "leaf", iteration = int.Parse(tag, System.Globalization.CultureInfo.InvariantCulture) });
        var leaf = new Frame { Id = "f4", Node = "leaf", Parent = "f1", Tag = tag };
        if (type == ForEach)
            leaf.Scope = new() { [IterationVariableNames.Store("loop", "currentItem")] = JsonValue.Create(Sentinel) };
        var state = new NativeState { Frames = new() { ["f1"] = new() { Id = "f1", Node = "loop", State = stored }, ["f4"] = leaf } };

        Assert.Equal([new RecoveryIterationPosition("loop", expected)], Project(services, Run(executable), state).IterationPath);
        leaf.Tag = "7";
        Assert.Null(Project(services, Run(executable), state).IterationPath);
    }

    [Theory]
    [InlineData("declared", 2L)]
    [InlineData("dynamic", null)]
    [InlineData("opaque", null)]
    [InlineData("unavailable", null)]
    [InlineData("other-frame-type", null)]
    public void Only_an_available_registration_that_binds_its_declared_class_projects_without_creating_it(
        string registrationKind, long? expected)
    {
        using var services = Open();
        var descriptor = services.GetRequiredService<Elsa.Activities.IActivityRegistry>()
            .Find(Types.For, BuiltInVersion)!.Descriptor;
        var creations = 0;
        Elsa.Activities.IActivityImplementation Create(IServiceProvider _)
        {
            creations++;
            throw new InvalidOperationException("The read path must not invoke a registration factory.");
        }

        var registration = registrationKind == "dynamic"
            ? new Elsa.Activities.ActivityRegistration(descriptor, Create)
            : new Elsa.Activities.ActivityRegistration(typeof(ForActivity), descriptor, Create,
                unavailable: registrationKind == "unavailable" ? "test-unavailable" : null,
                hasOpaqueFactory: registrationKind == "opaque");
        var state = Nested();
        var owner = state.Frames["f2"];
        if (registrationKind == "other-frame-type")
            owner.ActivityType = "Kernel.Native.HostedComposite:Elsa.While";

        Assert.Equal(expected, InstalledComposites.ProjectRecoveryPosition(services, registration, owner, state.Frames["f3"]));
        Assert.Equal(0, creations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_adapted_composite_does_not_project_positions_using_its_declaration(bool adapted)
    {
        const string activityType = "Tests.RecoveryProjectionBoundary";
        using var stock = Open();
        var descriptor = stock.GetRequiredService<Activities.IActivityRegistry>().Find(Types.For, BuiltInVersion)!.Descriptor with
        {
            Type = activityType,
            Version = VersionOf(activityType),
            Inputs = []
        };
        var creations = 0;
        var projectorCalls = 0;
        var registration = new Activities.ActivityRegistration(typeof(DeclaredProjectionComposite), descriptor, _ =>
        {
            creations++;
            return adapted ? new AdaptedProjectionComposite() : new DeclaredProjectionComposite();
        }, invocationType: adapted ? typeof(AdaptedProjectionComposite) : null);
        using var services = RegisteredParallelTests.Host.BuildServices(collection =>
        {
            collection.AddScoped(_ => registration);
            collection.AddKeyedSingleton<Func<int, JsonElement, Activities.ChildActivation, long?>>(
                typeof(DeclaredProjectionComposite), (version, state, child) =>
                {
                    projectorCalls++;
                    return version == 1 && child.Child == "pass" ? state.GetProperty("ordinal").GetInt64() : null;
                });
        });
        var executable = ExecutableOf("projection-boundary", "definition", Node("loop", activityType,
            slots: [Slot(ForActivity.BodySlotName, Node("pass", Types.Event, [Literal("EventName", "advance", "String")]))]));
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        Assert.Same(registration, registry.Find(activityType, "1.0.0"));
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });
        var waiting = await NativeTurn.StartAsync(model, workflow);
        var state = JsonSerializer.SerializeToElement(waiting.Native).Deserialize<NativeState>()!;
        var owner = Assert.Single(state.Frames.Values, frame => frame.Node == "loop");
        var child = Assert.Single(state.Frames.Values, frame => frame.Node == "pass");
        Assert.Equal(adapted ? 99 : 2, owner.State!["state"]!["ordinal"]!.GetValue<int>());
        Assert.Equal(owner.Id, child.Parent);
        var beforeRead = creations;
        Assert.True(beforeRead > 0);

        var retry = new KernelParkRecovery.ActivityRetry(child.Node, child.Id, "incident", "selection");
        var projected = Assert.Single(new KernelRecoveryIterationPaths(services).Project(Run(executable), state, [retry]));
        Assert.Equal(beforeRead, creations);
        Assert.Equal(retry, projected with { IterationPath = null });
        if (adapted)
            Assert.Null(projected.IterationPath);
        else
            Assert.Equal([new RecoveryIterationPosition("loop", 2)], projected.IterationPath);
        Assert.Equal(adapted ? 0 : 1, projectorCalls);
    }

    private abstract class ProjectionComposite(int ordinal) : Activities.CompositeActivity
    {
        public override void Execute(Activities.CompositeContext context)
        {
            context.SetState(new { ordinal });
            context.Schedule(Assert.Single(context.Children(ForActivity.BodySlotName)));
        }

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) => context.Complete();
    }

    private sealed class DeclaredProjectionComposite() : ProjectionComposite(2);
    private sealed class AdaptedProjectionComposite() : ProjectionComposite(99);

    [Fact]
    public async Task A_new_descending_For_checkpoints_the_original_ordinal_and_keeps_its_existing_tag()
    {
        using var services = Open();
        var loop = Node("loop", Types.For,
            [Literal("Start", 5, "Int32"), Literal("End", -3, "Int32"), Literal("Step", -3, "Int32")],
            Structure(ForActivity.StructureKind, new { body = "pass" }),
            [Slot(ForActivity.BodySlotName, Node("pass", Types.Event, [Literal("EventName", "advance", "String")]))]);
        var executable = ExecutableOf("descending", "definition", loop);
        var registry = services.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });
        var waiting = await NativeTurn.StartAsync(model, workflow);
        var expectedTags = new[] { "5", "2", "-1" };
        for (var position = 0; position < expectedTags.Length; position++)
        {
            var committed = JsonSerializer.SerializeToElement(waiting.Native).Deserialize<NativeState>()!;
            var pass = Assert.Single(committed.Frames.Values, frame => frame.Node == "pass");
            Assert.Equal(expectedTags[position], pass.Tag);
            var selection = new KernelParkRecovery.ActivityRetry(pass.Node, pass.Id, "incident", "selection");
            var projected = new KernelRecoveryIterationPaths(services).Project(Run(executable), committed, [selection]);
            Assert.Equal([new RecoveryIterationPosition("loop", position)], Assert.Single(projected).IterationPath);

            waiting = await waiting.DeliverAsync(model, new Message($"advance-{position}", NativeKinds.Resume,
                JsonSerializer.Serialize(new ResumeStimulus("advance", null))));
        }

        Assert.Equal(ActorStatus.Finished, waiting.Status);
    }

    private static ServiceProvider Open() => RegisteredParallelTests.Host.BuildServices(services =>
        new DispatchWorkflowDesignFeature().ConfigureServices(services));

    private static KernelParkRecovery.ActivityRetry Project(IServiceProvider services, KernelRunReader.Run run, NativeState state) =>
        Assert.Single(new KernelRecoveryIterationPaths(services).Project(run, state, [new("leaf", "f4", "incident", "selection")]));

    private static KernelRunReader.Run NestedRun(string? material = null, string? loopVersion = null) => Run(
        ExecutableOf("fixture", "definition", Node("outer", Bulk, version: BulkVersion, slots:
        [
            Slot("bulk-retained", Node("loop", Types.For, version: loopVersion, slots:
            [
                Slot("body", Node("transparent", Types.If, slots: [Slot("then", Node("leaf", Types.Event))]))
            ]))
        ])), material);

    private static NativeState Nested() => new()
    {
        Frames = new()
        {
            ["f1"] = new()
            {
                Id = "f1", Node = "outer",
                State = BulkState("loop", [0], [1])
            },
            ["f2"] = new()
            {
                Id = "f2", Node = "loop", Tag = "1", Parent = "f1", State = Range(2),
                Scope = new() { [IterationVariableNames.Store("outer", "currentIndex")] = JsonValue.Create(1) }
            },
            ["f3"] = new()
            {
                Id = "f3", Node = "transparent", Tag = "-1", Parent = "f2",
                Scope = new() { [IterationVariableNames.Store("loop", "index")] = JsonValue.Create(-1) }
            },
            ["f4"] = new() { Id = "f4", Node = "leaf", Tag = "7", Parent = "f3" }
        }
    };

    private static JsonNode BulkState(string child, int[] ended, int[] routed) => State(new
    {
        layout = new { dispatch = "dispatch", childCompleted = child, childFaulted = "failed" },
        items = new[] { Sentinel, Sentinel },
        passes = new { count = 2, next = 2, ended, routed }
    });

    private static JsonNode Range(long? ordinal) =>
        State(new { body = "transparent", index = -1, end = -3, step = -3, inclusive = false, ordinal });

    private static JsonNode State<T>(T value) => JsonSerializer.SerializeToNode(new { version = 1, state = value })!;

    private static KernelRunReader.Run Run(WorkflowExecutable executable, string? material = null)
    {
        var header = new WorkflowRunHeader(executable.Identity.ArtifactId, executable.Identity.DefinitionId, false, null, null)
        {
            Model = NativeExecutionModel.ModelKey
        };
        var selection = material switch
        {
            "no-material" => null,
            "wrong-material" => JsonSerializer.Serialize(executable.Identity with { ArtifactHash = "sha256:wrong" }),
            _ => JsonSerializer.Serialize(executable.Identity)
        };
        var typeData = JsonSerializer.Serialize(new { ExecutableSelection = selection });
        var actor = new ActorHeader(new ActorRef("fixture-actor"), WorkflowActor.ActorType, "tenant", ActorStatus.Running,
            null, null, null, typeData, new Dictionary<string, string>());
        var view = new ActorView(actor, null, null, 0);
        return new(KernelRunStates.From(view, header, executable.Identity, "tenant"), header, executable, view);
    }
}
