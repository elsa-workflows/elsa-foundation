using Elsa.Activities;
using System.Text.Json;
using Elsa.Activities.Graph.Runtime.Activities;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Runtime.Core.Constants;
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
    public async Task A_registered_leaf_that_does_not_declare_Background_is_refused()
    {
        var activityType = typeof(Complete);
        var refusal = await AssertRefusedAsync(Background(activityType), activityType);

        Assert.Equal(
            $"VF-BG-001: Background execution is not eligible for activity node '{SecretBindingCompilerFixture.NodeId}': " +
            "the activity does not declare [Background].",
            refusal.Message);
    }

    [Theory]
    [InlineData(ActivityExecutionPlacement.Background)]
    [InlineData(ActivityExecutionPlacement.Inline)] // [Background] runs there in any authored placement
    public async Task C9_refuses_a_script_activity_that_declares_Background(ActivityExecutionPlacement placement)
    {
        var node = SecretBindingCompilerFixture.Node(typeof(BackgroundScriptActivity)) with { ExecutionPlacement = placement };
        var refusal = await AssertRefusedAsync(node, typeof(BackgroundScriptActivity));

        Assert.Contains($"VF-BG-001 (C9): Background execution is not eligible for activity node '{SecretBindingCompilerFixture.NodeId}': ", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("variables reach a background step only through its inputs and output captures.", refusal.Message, StringComparison.Ordinal);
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

    private static Task<Elsa.Workflows.Publishing.Core.Models.WorkflowExecutableCompilationException> AssertRefusedAsync(ActivityNode root, Type activityType) =>
        SecretBindingCompilerFixture.AssertRefusedAsync(root, [activityType]);

    [Activity("Tests.BackgroundScriptActivity"), Version("1.0.0")]
    [Background]
    [ActivityScriptOutcomes("script")]
    public sealed class BackgroundScriptActivity : Activity<int>
    {
        [ActivityInput(Key = "script")]
        public string? Script { get; set; }

        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(1));
    }

    [Activity("Tests.BackgroundSafeTokenActivity"), Version("1.0.0")]
    [Background]
    public sealed class BackgroundSafeTokenActivity : Activity<int>
    {
        [ActivityInput(Key = "token")]
        public string? Token { get; set; }

        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(1));
    }

    [Activity("Tests.BackgroundSafeStreamInputActivity"), Version("1.0.0")]
    [Background]
    public sealed class BackgroundSafeStreamInputActivity : Activity<int>
    {
        [ActivityInput(Key = "content")]
        public Stream? Content { get; set; }

        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(1));
    }

    [Activity("Tests.BackgroundSafeAnyInputActivity"), Version("1.0.0")]
    [Background]
    public sealed class BackgroundSafeAnyInputActivity : Activity<int>
    {
        [ActivityInput(Key = "document")]
        public JsonElement? Document { get; set; }

        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(1));
    }
}
