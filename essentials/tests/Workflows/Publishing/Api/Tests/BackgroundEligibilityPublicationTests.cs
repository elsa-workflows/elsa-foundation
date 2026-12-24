using System.Text.Json;
using Elsa.Activities.Graph.Runtime;
using Elsa.Activities.Graph.Runtime.Activities;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ArgumentValue = Elsa.Expressions.Core.Models.ArgumentValue;
using VariableDefinition = Elsa.Expressions.Core.Models.VariableDefinition;
using WorkflowArgumentState = Elsa.Workflows.Design.Core.Models.ArgumentState;

namespace Elsa.Workflows.Publishing.Api.Tests;

/// <summary>
/// Spec 1230: publication refuses a background node through the one eligibility component, naming the criterion.
/// C1, C3, C4 and C5 are covered with the other background placement tests in <see cref="WorkflowExecutableCompilerTests"/>.
/// </summary>
public sealed class BackgroundEligibilityPublicationTests
{
    [Theory]
    [InlineData(typeof(Elsa.Activities.Do.Activities.Do))]
    [InlineData(typeof(Elsa.Activities.Flowchart.Activities.Flowchart))]
    [InlineData(typeof(Elsa.Activities.For.Activities.For))]
    [InlineData(typeof(Elsa.Activities.ForEach.Activities.ForEach))]
    [InlineData(typeof(Elsa.Activities.If.Activities.If))]
    [InlineData(typeof(Elsa.Activities.Parallel.Activities.Parallel))]
    [InlineData(typeof(Elsa.Activities.Sequence.Activities.Sequence))]
    [InlineData(typeof(Elsa.Activities.Switch.Activities.Switch))]
    [InlineData(typeof(Elsa.Activities.While.Activities.While))]
    public async Task C1_refuses_a_declared_composite_without_authored_children_or_structure(Type activityType)
    {
        var refusal = await AssertRefusedAsync(Background(activityType), activityType);

        Assert.Contains("VF-BG-001 (C1):", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("structural activities and nodes with children are not supported", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task C1_refuses_the_registered_Complete_activity_in_the_background()
    {
        var activityType = RegisteredCompleteType();
        var refusal = await AssertRefusedAsync(Background(activityType), activityType);

        Assert.Equal(
            $"VF-BG-001 (C1): Background execution is not eligible for activity node '{SecretBindingCompilerFixture.NodeId}': " +
            "structural activities and nodes with children are not supported.",
            refusal.Message);
    }

    [Fact]
    public async Task The_registered_Complete_activity_keeps_its_inline_artifact_identity()
    {
        var activityType = RegisteredCompleteType();
        var executable = await SecretBindingCompilerFixture.CompileAsync(
            SecretBindingCompilerFixture.Node(activityType), [activityType]);

        Assert.Equal("Elsa.Complete", executable.RootActivity.ActivityType);
        Assert.Equal(ActivityExecutionPlacement.Inline, executable.RootActivity.ExecutionPlacement);
        Assert.Equal("sha256:2a0fb48013c1ce5775fb4bb5af6920a4a377507478d5189e146da7adaa50b50d",
            executable.Identity.ArtifactHash);
    }

    [Fact]
    public async Task Parallel_keeps_its_published_fault_and_rescheduling_metadata()
    {
        var activityType = typeof(Elsa.Activities.Parallel.Activities.Parallel);
        var executable = await SecretBindingCompilerFixture.CompileAsync(SecretBindingCompilerFixture.Node(activityType), [activityType]);

        Assert.Equal("Elsa.Parallel", executable.RootActivity.ActivityType);
        Assert.Equal(RuntimeMetadataKeys.StructuralFaultHandlingChild, executable.RootActivity.Metadata[RuntimeMetadataKeys.StructuralFaultHandling]);
        Assert.Equal("true", executable.RootActivity.Metadata[RuntimeMetadataKeys.AcceptsRescheduledFaultedChild]);
    }

    [Fact]
    public async Task Flowchart_keeps_its_published_child_fault_handling()
    {
        var activityType = typeof(Elsa.Activities.Flowchart.Activities.Flowchart);
        var executable = await SecretBindingCompilerFixture.CompileAsync(SecretBindingCompilerFixture.Node(activityType), [activityType]);

        Assert.Equal("Elsa.Flowchart", executable.RootActivity.ActivityType);
        Assert.Equal(RuntimeMetadataKeys.StructuralFaultHandlingChild, executable.RootActivity.Metadata[RuntimeMetadataKeys.StructuralFaultHandling]);
        Assert.DoesNotContain(RuntimeMetadataKeys.AcceptsRescheduledFaultedChild, executable.RootActivity.Metadata.Keys);
    }

    [Fact]
    public async Task C2_refuses_a_stateful_activity_in_the_background()
    {
        var refusal = await AssertRefusedAsync(Background(typeof(BackgroundSafeStatefulActivity)), typeof(BackgroundSafeStatefulActivity));

        Assert.Contains("VF-BG-001 (C2):", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("stateful activities are not supported", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task C9_refuses_a_variable_reader_in_the_background_and_admits_it_inline()
    {
        var refusal = await AssertRefusedAsync(Background(typeof(BackgroundSafeVariableReader)), typeof(BackgroundSafeVariableReader));

        Assert.Contains(
            $"VF-BG-001 (C9): Background execution is not eligible for activity node '{SecretBindingCompilerFixture.NodeId}': the activity reads variables by name; " +
            "variables reach a background step only through its inputs and output captures.",
            refusal.Message, StringComparison.Ordinal);

        var inline = await SecretBindingCompilerFixture.CompileAsync(
            SecretBindingCompilerFixture.Node(typeof(BackgroundSafeVariableReader)), [typeof(BackgroundSafeVariableReader)]);
        Assert.Equal(ActivityExecutionPlacement.Inline, inline.RootActivity.ExecutionPlacement);
    }

    // Spec 1231 T032 (FR-030, SC-005): publication refuses each step-variable signal in the background with VF-BG-001 (C9).
    [Theory]
    [InlineData(typeof(BackgroundSafeMarkedActivity), "[AccessesUndeclaredVariables]")]
    [InlineData(typeof(BackgroundSafeWritableReferenceActivity), "input 'Balance' is a VariableReference")]
    [InlineData(typeof(BackgroundSafeReadOnlyReferenceActivity), "input 'Balance' is a ReadOnlyVariableReference")]
    public async Task C9_refuses_a_step_variable_signal_in_the_background(Type activityType, string signal)
    {
        var inputs = activityType == typeof(BackgroundSafeMarkedActivity)
            ? []
            : new[]
            {
                new WorkflowArgumentState("Balance",
                    ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new { referenceKey = "balance", declaringScopeId = "workflow" }), "Variable"),
                    null, null, null, null)
            };

        var refusal = await SecretBindingCompilerFixture.AssertRefusedAsync(Background(activityType, inputs), [activityType],
            variables: [new VariableDefinition("balance", "balance", new TypeReference("Decimal"), null, null)]);

        Assert.Contains($"VF-BG-001 (C9): Background execution is not eligible for activity node '{SecretBindingCompilerFixture.NodeId}': ", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(signal, refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task C10_refuses_a_sensitive_input_that_is_not_a_secret_reference()
    {
        var sensitive = new WorkflowArgumentState("token", ArgumentValue.FromClr(JsonSerializer.SerializeToElement("p@ss"), "Literal"), null, null, null, IsSensitive: true);

        var refusal = await AssertRefusedAsync(Background(typeof(BackgroundSafeTokenActivity), sensitive), typeof(BackgroundSafeTokenActivity));

        Assert.Contains("VF-BG-001 (C10):", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("input 'token' is sensitive or encryption-required and would lose its protection", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task C10_refuses_a_stream_input_bound_to_a_variable()
    {
        var input = new WorkflowArgumentState("content", ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new { referenceKey = "content" }), "Variable"), null, null, null, null);
        var variables = new[] { new VariableDefinition("content", "Content", new TypeReference("Stream"), null, null) };

        var refusal = await Assert.ThrowsAnyAsync<Exception>(() => SecretBindingCompilerFixture.CompileAsync(
            Background(typeof(BackgroundSafeStreamInputActivity), input), [typeof(BackgroundSafeStreamInputActivity)], variables: variables));

        Assert.Contains("VF-BG-001 (C10):", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("input 'content'", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task C10_admits_an_optional_input_the_author_left_unbound()
    {
        // The compiler pins an unbound optional input as an absent literal; nothing travels to the worker.
        var executable = await SecretBindingCompilerFixture.CompileAsync(
            Background(typeof(BackgroundSafeStreamInputActivity)), [typeof(BackgroundSafeStreamInputActivity)]);

        Assert.Equal(ActivityExecutionPlacement.Background, executable.RootActivity.ExecutionPlacement);
        Assert.Equal(ValuePresence.Absent, executable.RootActivity.InputBindings["content"].Literal!.Presence);
    }

    [Fact]
    public async Task C10_admits_a_secret_reference_and_an_Any_input()
    {
        var secret = await SecretBindingCompilerFixture.CompileAsync(
            Background(typeof(BackgroundSafeTokenActivity), SecretBindingCompilerFixture.Secret("token")), [typeof(BackgroundSafeTokenActivity)]);
        Assert.Equal(ActivityExecutionPlacement.Background, secret.RootActivity.ExecutionPlacement);
        Assert.Equal(RuntimeInputBindingSource.SecretRead, secret.RootActivity.InputBindings["token"].Source);

        var json = new WorkflowArgumentState("document", ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new { a = 1 }), "Literal"), null, null, null, null);
        var any = await SecretBindingCompilerFixture.CompileAsync(
            Background(typeof(BackgroundSafeAnyInputActivity), json), [typeof(BackgroundSafeAnyInputActivity)]);
        Assert.Equal(ActivityExecutionPlacement.Background, any.RootActivity.ExecutionPlacement);
    }

    private static ActivityNode Background(Type activityType, params WorkflowArgumentState[] inputs) =>
        SecretBindingCompilerFixture.Node(activityType, inputs) with { ExecutionPlacement = ActivityExecutionPlacement.Background };

    private static Type RegisteredCompleteType()
    {
        var services = new ServiceCollection();
        new GraphActivitiesRuntimeHostingFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetRequiredService<global::Elsa.Activities.IActivityRegistry>().All);
        Assert.Same(typeof(Complete), registration.ImplementationType);
        return registration.ImplementationType!;
    }

    private static Task<Elsa.Workflows.Publishing.Core.Models.WorkflowExecutableCompilationException> AssertRefusedAsync(ActivityNode root, Type activityType) =>
        SecretBindingCompilerFixture.AssertRefusedAsync(root, [activityType]);

    [BackgroundExecutionSafe]
    public sealed class BackgroundSafeStatefulActivity : Activity<int>, IStatefulActivity
    {
        protected override ValueTask<ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(1));

        public ValueTask<ActivityTransition> ResumeAsync(ActivityResumeRequest request) => throw new NotSupportedException();
    }

    [BackgroundExecutionSafe]
    public sealed class BackgroundSafeVariableReader : Activity<int>, IRuntimeScopedVariableReader
    {
        protected override ValueTask<ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(1));
    }

    [BackgroundExecutionSafe]
    [AccessesUndeclaredVariables]
    public sealed class BackgroundSafeMarkedActivity : Activity<int>
    {
        protected override ValueTask<ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(1));
    }

    [BackgroundExecutionSafe]
    public sealed class BackgroundSafeWritableReferenceActivity : Activity<int>
    {
        [ActivityInput]
        public VariableReference<decimal> Balance { get; set; } = default!;

        protected override ValueTask<ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(1));
    }

    [BackgroundExecutionSafe]
    public sealed class BackgroundSafeReadOnlyReferenceActivity : Activity<int>
    {
        [ActivityInput]
        public ReadOnlyVariableReference<decimal> Balance { get; set; } = default!;

        protected override ValueTask<ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(1));
    }

    [BackgroundExecutionSafe]
    public sealed class BackgroundSafeTokenActivity : Activity<int>
    {
        [ActivityInput(Key = "token")]
        public string? Token { get; set; }

        protected override ValueTask<ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(1));
    }

    [BackgroundExecutionSafe]
    public sealed class BackgroundSafeStreamInputActivity : Activity<int>
    {
        [ActivityInput(Key = "content")]
        public Stream? Content { get; set; }

        protected override ValueTask<ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(1));
    }

    [BackgroundExecutionSafe]
    public sealed class BackgroundSafeAnyInputActivity : Activity<int>
    {
        [ActivityInput(Key = "document")]
        public JsonElement? Document { get; set; }

        protected override ValueTask<ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(1));
    }
}
