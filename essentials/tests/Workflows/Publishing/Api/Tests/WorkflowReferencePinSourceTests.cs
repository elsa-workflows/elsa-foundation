using System.Text.Json;
using Elsa.Activities;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using RuntimeActivityDescriptor = Elsa.Workflows.Runtime.Core.Models.RuntimeActivityDescriptor;

namespace Elsa.Workflows.Publishing.Api.Tests;

/// <summary>
/// Publication pins the workflow that a literal workflow-reference input names: the one live published artifact in the
/// parent's tenant or without a tenant.
/// </summary>
public sealed class WorkflowReferencePinSourceTests
{
    private const string ActivityType = "Test.Launch";
    private static readonly DateTimeOffset Now = new(2026, 7, 16, 12, 0, 0, TimeSpan.Zero);
    private readonly InMemoryWorkflowExecutableStore _executables = new();
    private readonly InMemoryWorkflowExecutableSourceReferenceStore _references = new();

    [Theory]
    [InlineData(WorkflowExecutableReferenceScope.Published)]
    [InlineData(WorkflowExecutableReferenceScope.TestRun)]
    public async Task A_literal_target_is_pinned_to_its_published_artifact_and_source(WorkflowExecutableReferenceScope parentScope)
    {
        // The artifact keeps the definition that first produced it; the selected reference owns the target's provenance.
        var child = await SaveAsync("child-artifact", "first-content-owner");
        await SaveAsync("test-run-artifact");
        await _references.SaveAsync(Source("published", child.ArtifactId));
        await _references.SaveAsync(Source("published-again", child.ArtifactId));
        await _references.SaveAsync(Source("test-run", "test-run-artifact", scope: WorkflowExecutableReferenceScope.TestRun));

        AssertPin(await PinAsync(Launch("launch"), scope: parentScope), child, "published");
    }

    [Fact]
    public async Task A_target_in_a_nested_slot_is_pinned()
    {
        var child = await SaveAsync("child-artifact");
        await _references.SaveAsync(Source("published", child.ArtifactId));

        var contribution = await PinAsync(Node("root", "Test.Container", [], new ExecutableChildSlot("Body", [Launch("launch")])));

        AssertPin(contribution, child, "published");
    }

    [Fact]
    public async Task A_target_given_by_an_expression_is_not_pinned()
    {
        var contribution = await PinAsync(Node("launch", ActivityType, [new("Target", new ValueTypeDescriptor("String"),
            ValueProtectionPolicy.InstanceInline, RuntimeInputBindingSource.Expression, expression: new RuntimeExpressionBinding("JavaScript", "target()"))]));

        Assert.Empty(contribution.NodeMetadata);
        Assert.Empty(contribution.Dependencies);
    }

    [Fact]
    public async Task A_target_that_is_not_published_or_no_longer_live_is_refused()
    {
        var missing = await RefusedAsync();
        Assert.Equal(("launch", "child"), (missing.ExecutableNodeId, missing.TargetDefinitionId));
        Assert.Same(missing, WorkflowExecutableTargetNotPublishedException.Find(new WorkflowExecutableCompilationException("parent", "parent-v1",
            missing.Message, new AggregateException(new InvalidOperationException("other"), missing))));

        await _references.SaveAsync(Source("source", "expired") with { ExpiresAt = Now });
        await RefusedAsync();
        await _references.SaveAsync(Source("source", "test-run", scope: WorkflowExecutableReferenceScope.TestRun));
        await RefusedAsync();
        await _references.SaveAsync(Source("source", "retired") with { DeletedAt = Now });
        await RefusedAsync();
    }

    [Fact]
    public async Task Two_live_artifacts_are_ambiguous()
    {
        await _references.SaveAsync(Source("a", "artifact-a"));
        await _references.SaveAsync(Source("b", "artifact-b"));

        Assert.Contains("one live published workflow", (await RefusedAsync()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_parent_sees_the_publications_of_its_own_tenant_and_those_without_a_tenant()
    {
        // Spec 1255 FR-004: the same candidates that a target given by an expression has when the step runs.
        var shared = await SaveAsync("shared-artifact");
        var own = await SaveAsync("own-artifact");
        await _references.SaveAsync(Source("own", own.ArtifactId, tenant: "tenant-a"));
        AssertPin(await PinAsync(Launch("launch"), "tenant-a"), own, "own");
        await RefusedAsync("tenant-b");

        await _references.SaveAsync(Source("shared", shared.ArtifactId));
        AssertPin(await PinAsync(Launch("launch"), "tenant-b"), shared, "shared");
        await RefusedAsync("tenant-a");
    }

    [Fact]
    public async Task A_replaced_publication_is_pinned_the_next_time_the_parent_is_published()
    {
        var first = await SaveAsync("child-v1");
        var second = await SaveAsync("child-v2");
        await _references.SaveAsync(Source("v1", first.ArtifactId));
        AssertPin(await PinAsync(Launch("launch")), first, "v1");

        await _references.RetireAsync("v1", Now, "replaced");
        await _references.SaveAsync(Source("v2", second.ArtifactId));

        AssertPin(await PinAsync(Launch("launch")), second, "v2");
    }

    [Fact]
    public async Task A_target_whose_executable_is_missing_is_refused()
    {
        await _references.SaveAsync(Source("published", "missing-artifact"));

        var error = await Assert.ThrowsAsync<ArgumentException>(() => PinAsync(Launch("launch")));

        Assert.Contains("requires a current published child executable", error.Message, StringComparison.Ordinal);
    }

    private async Task<WorkflowExecutableTargetNotPublishedException> RefusedAsync(string? tenant = null) =>
        await Assert.ThrowsAsync<WorkflowExecutableTargetNotPublishedException>(() => PinAsync(Launch("launch"), tenant));

    private async Task<ExecutableCompilationContribution> PinAsync(ExecutableNode root, string? tenant = null,
        WorkflowExecutableReferenceScope scope = WorkflowExecutableReferenceScope.Published) =>
        await new WorkflowReferencePinSource(_references, _executables, new FakeTimeProvider(Now), new LaunchRegistry()).GetContributionAsync(new(
            new WorkflowExecutableCompileRequest("parent-version", scope, Now, Now, null, "artifact-", TenantId: tenant),
            new WorkflowExecutableCompileSource("parent", "parent-version", "1.0.0", WorkflowDefinitionState.Empty, "WorkflowDefinitionVersion",
                "parent-version", "1.0.0"),
            root));

    private static void AssertPin(ExecutableCompilationContribution contribution, WorkflowExecutableIdentity expected, string source)
    {
        var metadata = Assert.Single(contribution.NodeMetadata);
        Assert.Equal(("launch", WorkflowReferencePin.MetadataPrefix + "Target"), (metadata.ExecutableNodeId, metadata.Key));
        var pin = JsonSerializer.Deserialize<WorkflowReferencePin>(metadata.Value, JsonSerializerOptions.Web)!;
        Assert.Equal(expected, pin.Executable);
        Assert.Equal((source, "child"), (pin.Source.SourceReferenceId, pin.Source.DefinitionId));
        var dependency = Assert.Single(contribution.Dependencies);
        Assert.Equal(("launch", expected.ArtifactId, expected.ArtifactHash), (dependency.ExecutableNodeId, dependency.ArtifactId, dependency.ArtifactHash));
    }

    private async Task<WorkflowExecutableIdentity> SaveAsync(string artifact, string definition = "child")
    {
        var executable = new WorkflowExecutable(new WorkflowExecutableIdentity(artifact, definition, "child-version", "1.0.0", "sha256:" + artifact),
            Node("child-root", "Test.Root", []), new Dictionary<string, WorkflowExecutableResumeTarget>(), Now, new Dictionary<string, string>(),
            new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion, []), [], IncidentStrategyBuiltIns.FaultReference);
        await _executables.SaveAsync(executable);
        return executable.Identity;
    }

    private static WorkflowExecutableSourceReference Source(string id, string artifact, string? tenant = null,
        WorkflowExecutableReferenceScope scope = WorkflowExecutableReferenceScope.Published) =>
        new(id, artifact, "WorkflowDefinitionVersion", "child-version", "1.0.0", "child", "child-version", "1.0.0", Now,
            scope == WorkflowExecutableReferenceScope.Published ? Now : null, scope, TenantId: tenant);

    private static ExecutableNode Launch(string id) =>
        Node(id, ActivityType, [new("Target", new ValueTypeDescriptor("String"), ValueProtectionPolicy.InstanceInline, RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(new ValueTypeDescriptor("String"), JsonSerializer.SerializeToElement("child"), ValueProtectionPolicy.InstanceInline))]);

    private static ExecutableNode Node(string id, string type, IEnumerable<RuntimeInputBinding> inputs, params ExecutableChildSlot[] slots) =>
        new(id, id, type, "1.0.0",
            new RuntimeActivityDescriptor("test", RuntimeActivityDescriptor.InitialSchemaVersion, JsonSerializer.SerializeToElement(new { })),
            inputs.ToDictionary(input => input.InputKey), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>(), slots);

    private sealed class LaunchRegistry : IActivityRegistry
    {
        public IReadOnlyList<ActivityRegistration> All { get; } =
        [
            new(new ActivityDescriptor(ActivityType, "1.0.0", ActivityKind.Leaf, [new("Target", "String", Required: true, WorkflowReference: true)],
                [], ["Done"], [], null, IsTrigger: false, SideEffectProfile.External, EffectFree: false, WaitsOnTimerOnly: false, Background: null,
                new("Launch")), _ => throw new NotSupportedException())
        ];

        public ActivityRegistration? Find(string type, string version) =>
            All.SingleOrDefault(registration => registration.Descriptor.Type == type && registration.Descriptor.Version == version);
    }
}
