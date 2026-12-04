using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts.Alterations;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Models.Alterations;
using Elsa.Workflows.Runtime.Services;
using Elsa.Workflows.Runtime.Services.Alterations;
using Elsa.Workflows.Runtime.Services.Alterations.Handlers;
using Elsa.Workflows.Runtime.Services.Executables;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests.Alterations;

public sealed partial class ModifyVariableAlterationHandlerTests
{
    [Theory]
    [InlineData("Int32")]
    [InlineData("DateTime")]
    [InlineData("String")]
    public async Task Operator_null_assignments_are_kept_as_null_for_every_type_without_applying_workflow_default_on_null(string alias)
    {
        var identity = new WorkflowExecutableIdentity("null-artifact", "definition", "version", "1", "hash");
        var type = new ValueTypeDescriptor(alias);
        var original = Executable(identity, type, ValueProtectionPolicy.InstanceInline);
        var executable = new WorkflowExecutable(original.Identity, original.RootActivity, original.ResumeTargets, original.CreatedAt,
            original.CompatibilityMetadata, original.InputContract, original.Dependencies, original.RuntimeRequirements,
            original.StorageDriverRequirements, original.IncidentStrategy, original.PersistenceMode, original.WorkflowVariables, new(true, false));
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(executable);
        var staging = new Staging();
        var result = await new ModifyVariableAlterationHandler(store).PreflightAsync(Context(Workflow(identity, 1, type, ValueProtectionPolicy.InstanceInline), 1,
            staging, new { variableKey = "stable-name", value = (object?)null }));
        // A variable accepts null whatever its type (ADR 0045 section 2); the workflow's default-on-null never substitutes here.
        Assert.True(result.IsAccepted);
        var workflow = Workflow(identity, 1, type, ValueProtectionPolicy.InstanceInline);
        var builder = new WorkflowAlterationRuntimeCheckpointStateBuilder(workflow);
        Assert.IsAssignableFrom<IWorkflowAlterationRuntimeCheckpointStagedChange>(Assert.Single(staging.StagedChanges)).Apply(builder);
        Assert.Equal(ValuePresence.ExplicitNull, builder.WorkflowExecution.RootVariableFrame!.Values["stable-name"].Presence);
    }

    [Fact]
    public async Task PreflightAsync_UsesStableKeyCapturedRevisionAndDeclaredProtection()
    {
        var identity = new WorkflowExecutableIdentity("artifact", "definition", "version", "1", "hash");
        var executableStore = new InMemoryWorkflowExecutableStore();
        await executableStore.SaveAsync(Executable(identity));
        var handler = new ModifyVariableAlterationHandler(executableStore);
        var workflow = Workflow(identity, revision: 4);
        var staging = new Staging();

        var result = await handler.PreflightAsync(Context(workflow, 4, staging, new { variableKey = "stable-name", value = "replacement" }));

        Assert.True(result.IsAccepted);
        var change = Assert.IsAssignableFrom<IWorkflowAlterationRuntimeCheckpointStagedChange>(Assert.Single(staging.StagedChanges));
        var builder = new WorkflowAlterationRuntimeCheckpointStateBuilder(workflow);
        change.Apply(builder);
        var replacement = builder.WorkflowExecution.RootVariableFrame!.Values["stable-name"];
        Assert.Equal("String", replacement.Type.Alias);
        Assert.Equal(ValueProtectionPolicy.InstanceInline, replacement.Policy);
        Assert.Equal("replacement", replacement.InlineValue!.Value.GetString());
        var fact = Assert.Single(Assert.IsAssignableFrom<IAlterationHistorySource>(change).HistoryFacts(DateTimeOffset.UnixEpoch));
        Assert.Equal(RuntimeHistorySourceFactKind.DurableStateRecorded, fact.Kind);
        Assert.Equal("root-variable-assignment", fact.ReasonCode);
        Assert.DoesNotContain("stable-name", JsonSerializer.Serialize(fact), StringComparison.Ordinal);
        Assert.DoesNotContain("replacement", JsonSerializer.Serialize(fact), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreflightAsync_RejectsMissingOrStaleRootVariableWithoutStaging()
    {
        var identity = new WorkflowExecutableIdentity("artifact", "definition", "version", "1", "hash");
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(Executable(identity));
        var handler = new ModifyVariableAlterationHandler(store);
        var staging = new Staging();

        var stale = await handler.PreflightAsync(Context(Workflow(identity, 4), 3, staging, new { variableKey = "stable-name", value = "replacement" }));
        var missing = await handler.PreflightAsync(Context(Workflow(identity, 4), 4, staging, new { variableKey = "unknown", value = "replacement" }));

        Assert.Equal("RootVariableFrameRevisionConflict", stale.Failure!.Code);
        Assert.Equal("VariableNotDeclared", missing.Failure!.Code);
        Assert.Empty(staging.StagedChanges);
    }

    [Fact]
    public async Task PreflightAsync_RejectsOutOfRangeIntegralAndUnsupportedProtectedReplacement()
    {
        var integerIdentity = new WorkflowExecutableIdentity("integer-artifact", "definition", "version", "1", "hash");
        var protectedIdentity = new WorkflowExecutableIdentity("protected-artifact", "definition", "version", "1", "hash");
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(Executable(integerIdentity, new ValueTypeDescriptor("Int32"), ValueProtectionPolicy.InstanceInline));
        await store.SaveAsync(Executable(protectedIdentity, new ValueTypeDescriptor("String"), new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.External)));
        var handler = new ModifyVariableAlterationHandler(store);
        var staging = new Staging();

        var fractional = await handler.PreflightAsync(Context(Workflow(integerIdentity, 1, new ValueTypeDescriptor("Int32"), ValueProtectionPolicy.InstanceInline), 1, staging, new { variableKey = "stable-name", value = 1.5 }));
        var protectedValue = await handler.PreflightAsync(Context(Workflow(protectedIdentity, 1, new ValueTypeDescriptor("String"), new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.External)), 1, staging, new { variableKey = "stable-name", value = "replacement" }));

        Assert.Equal("VariableValueTypeMismatch", fractional.Failure!.Code);
        Assert.Equal("VariableProtectionPolicyUnsupported", protectedValue.Failure!.Code);
        Assert.Empty(staging.StagedChanges);
    }

    [Fact]
    public async Task PreflightAsync_RejectsNormalizedOrShadowedKeysWithoutMutatingTheRootFrame()
    {
        var identity = new WorkflowExecutableIdentity("artifact", "definition", "version", "1", "hash");
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(Executable(identity));
        var handler = new ModifyVariableAlterationHandler(store);
        var workflow = Workflow(identity, 2);
        var staging = new Staging();

        var result = await handler.PreflightAsync(Context(workflow, 2, staging, new { variableKey = " stable-name", value = "replacement" }));

        Assert.Equal("InvalidModifyVariablePayload", result.Failure!.Code);
        Assert.Empty(staging.StagedChanges);
        Assert.Equal("before", workflow.RootVariableFrame!.Values["stable-name"].InlineValue!.Value.GetString());
    }

    [Fact]
    public async Task PreflightAsync_AppliesOrderedModificationsAgainstTheCapturedOriginalRevision()
    {
        var identity = new WorkflowExecutableIdentity("artifact-multiple", "definition", "version", "1", "hash");
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(new WorkflowExecutable(
            identity,
            new ExecutableNode("root", "root", "test", "1", "test", JsonSerializer.SerializeToElement(new { }), new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>()),
            new Dictionary<string, WorkflowExecutableResumeTarget>(),
            DateTimeOffset.UnixEpoch,
            new Dictionary<string, string>(),
            inputContract: null,
            dependencies: null,
            runtimeRequirements: null,
            storageDriverRequirements: null,
            IncidentStrategyBuiltIns.FaultReference,
            workflowVariables:
            [
                new RuntimeVariableDeclaration("first", "First", new ValueTypeDescriptor("String"), ValueProtectionPolicy.InstanceInline),
                new RuntimeVariableDeclaration("second", "Second", new ValueTypeDescriptor("String"), ValueProtectionPolicy.InstanceInline)
            ]));
        var workflow = Workflow(identity, 4) with
        {
            RootVariableFrame = new VariableFrameState(
                "root",
                "workflow",
                "workflow",
                null,
                VariableFrameKind.Root,
                new Dictionary<string, ValueEnvelope>
                {
                    ["first"] = ValueEnvelope.Inline(new ValueTypeDescriptor("String"), JsonSerializer.SerializeToElement("before-1"), ValueProtectionPolicy.InstanceInline),
                    ["second"] = ValueEnvelope.Inline(new ValueTypeDescriptor("String"), JsonSerializer.SerializeToElement("before-2"), ValueProtectionPolicy.InstanceInline)
                },
                4)
        };
        var job = new WorkflowAlterationJobState(
            "job",
            "plan",
            workflow.WorkflowExecutionId,
            "tenant",
            0,
            WorkflowAlterationJobStatus.Running,
            new WorkflowAlterationJobClaim("worker", "claim", DateTimeOffset.MaxValue),
            1,
            [],
            null,
            null,
            DateTimeOffset.UnixEpoch,
            null,
            null,
            0,
            new WorkflowAlterationCapturedConcurrency("1", 4, identity));
        var projected = new WorkflowAlterationProjectedState([workflow]);
        var staging = new Staging();
        var handler = new ModifyVariableAlterationHandler(store);

        var first = await handler.PreflightAsync(new WorkflowAlterationPreflightContext(
            job,
            new WorkflowAlterationEnvelope("ModifyVariable", 1, JsonSerializer.SerializeToElement(new { variableKey = "first", value = "after-1" })),
            0,
            projected,
            staging));
        var second = await handler.PreflightAsync(new WorkflowAlterationPreflightContext(
            job,
            new WorkflowAlterationEnvelope("ModifyVariable", 1, JsonSerializer.SerializeToElement(new { variableKey = "second", value = "after-2" })),
            1,
            projected,
            staging));

        Assert.True(first.IsAccepted);
        Assert.True(second.IsAccepted);
        var builder = new WorkflowAlterationRuntimeCheckpointStateBuilder(workflow);
        foreach (var change in staging.StagedChanges.Cast<IWorkflowAlterationRuntimeCheckpointStagedChange>())
            change.Apply(builder);
        Assert.Equal(6, builder.WorkflowExecution.RootVariableFrame!.Revision);
        Assert.Equal("after-1", builder.WorkflowExecution.RootVariableFrame.Values["first"].InlineValue!.Value.GetString());
        Assert.Equal("after-2", builder.WorkflowExecution.RootVariableFrame.Values["second"].InlineValue!.Value.GetString());
    }

    // Spec 1221 FR-023 (T034): with per-variable versions captured, only a change to the target variable conflicts; a
    // write to another variable that moved the frame revision does not.
    [Fact]
    public async Task PreflightAsync_ChecksTheTargetVariablesOwnVersionNotTheFrameRevision()
    {
        var identity = new WorkflowExecutableIdentity("artifact", "definition", "version", "1", "hash");
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(Executable(identity));
        var handler = new ModifyVariableAlterationHandler(store);
        var payload = new { variableKey = "stable-name", value = "corrected" };
        var captured = new Dictionary<string, long> { ["stable-name"] = 0 };

        // The frame revision moved past the captured one, but the target variable is still at version 0.
        var unrelatedStaging = new Staging();
        var unrelated = await handler.PreflightAsync(Context(Workflow(identity, revision: 9), capturedRevision: 4, unrelatedStaging, payload, captured));

        // The target variable itself moved to version 1 after capture.
        var moved = Workflow(identity, revision: 4);
        moved = moved with { RootVariableFrame = moved.RootVariableFrame!.Set("stable-name", Inline("other"), 4) };
        var movedStaging = new Staging();
        var conflict = await handler.PreflightAsync(Context(moved, capturedRevision: 4, movedStaging, payload, captured));

        Assert.True(unrelated.IsAccepted);
        var builder = new WorkflowAlterationRuntimeCheckpointStateBuilder(Workflow(identity, revision: 9));
        Assert.IsAssignableFrom<IWorkflowAlterationRuntimeCheckpointStagedChange>(Assert.Single(unrelatedStaging.StagedChanges)).Apply(builder);
        var version = builder.WorkflowExecution.RootVariableFrame!.VersionOf("stable-name");
        Assert.Equal(1, version.Version);
        Assert.Equal(VariableWriteSource.Alteration, version.Writer!.Source);
        Assert.Equal("alteration:job", version.Writer.InvocationId);

        Assert.Equal("VariableVersionConflict", conflict.Failure!.Code);
        Assert.Empty(movedStaging.StagedChanges);
    }

    private static ValueEnvelope Inline(string value) =>
        ValueEnvelope.Inline(new ValueTypeDescriptor("String"), JsonSerializer.SerializeToElement(value), ValueProtectionPolicy.InstanceInline);

    private static WorkflowAlterationPreflightContext Context(
        WorkflowExecutionState workflow,
        long capturedRevision,
        Staging staging,
        object payload,
        IReadOnlyDictionary<string, long>? capturedVersions = null) =>
        new(new WorkflowAlterationJobState("job", "plan", workflow.WorkflowExecutionId, "tenant", 0, WorkflowAlterationJobStatus.Running,
                new WorkflowAlterationJobClaim("worker", "claim", DateTimeOffset.MaxValue), 1, [], null, null, DateTimeOffset.UnixEpoch, null, null, 0,
                new Elsa.Workflows.Runtime.Core.Models.Alterations.WorkflowAlterationCapturedConcurrency("1", capturedRevision, workflow.PinnedExecutable, RootVariableVersions: capturedVersions)),
            new Elsa.Workflows.Runtime.Core.Models.Alterations.WorkflowAlterationEnvelope("ModifyVariable", 1, JsonSerializer.SerializeToElement(payload)), 0,
            new WorkflowAlterationProjectedState([workflow]), staging);

    private static WorkflowExecutionState Workflow(WorkflowExecutableIdentity identity, long revision, ValueTypeDescriptor? type = null, ValueProtectionPolicy? policy = null) => new("workflow", identity, WorkflowExecutionStatus.Running,
        null, DateTimeOffset.UnixEpoch, null, DateTimeOffset.UnixEpoch, null, null, null, "tenant", new Dictionary<string, string>())
    {
        RootVariableFrame = new VariableFrameState("root", "workflow", "workflow", null, VariableFrameKind.Root,
            new Dictionary<string, ValueEnvelope> { ["stable-name"] = ValueEnvelope.Inline(type ?? new ValueTypeDescriptor("String"), JsonSerializer.SerializeToElement("before"), policy ?? ValueProtectionPolicy.InstanceInline) }, revision)
    };

    private static WorkflowExecutable Executable(WorkflowExecutableIdentity identity, ValueTypeDescriptor? variableType = null, ValueProtectionPolicy? policy = null) => new(identity,
        new ExecutableNode("root", "root", "test", "1", "test", JsonSerializer.SerializeToElement(new { }), new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>()),
        new Dictionary<string, WorkflowExecutableResumeTarget>(), DateTimeOffset.UnixEpoch, new Dictionary<string, string>(), inputContract: null, dependencies: null,
        runtimeRequirements: null, storageDriverRequirements: null, IncidentStrategyBuiltIns.FaultReference,
        workflowVariables: [new RuntimeVariableDeclaration("stable-name", "VisibleName", variableType ?? new ValueTypeDescriptor("String"), policy ?? ValueProtectionPolicy.InstanceInline)]);

    private sealed class Staging : IWorkflowAlterationStagingWorkspace
    {
        public List<IWorkflowAlterationStagedChange> StagedChanges { get; } = [];
        IReadOnlyList<IWorkflowAlterationStagedChange> IWorkflowAlterationStagingWorkspace.StagedChanges => StagedChanges;
        public void Stage(IWorkflowAlterationStagedChange change) => StagedChanges.Add(change);
    }
}
