using System.Reflection;
using System.Text.Json;
using Elsa.Activities.Bpmn.Activities;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Primitives.Activities;
using Elsa.Activities.Runtime.Core.Attributes;
using Delay = Elsa.Activities.Scheduling.Activities.Delay;
using TimerActivity = Elsa.Activities.Scheduling.Activities.Timer;
using Elsa.Activities.Scripting.Activities;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using ArgumentValue = Elsa.Expressions.Core.Models.ArgumentValue;
using SequenceActivity = Elsa.Activities.Sequence.Activities.Sequence;
using WorkflowArgumentState = Elsa.Workflows.Design.Core.Models.ArgumentState;

namespace Elsa.Workflows.Publishing.Api.Tests;

/// <summary>
/// Spec 1230 US5: the Essentials built-ins the assessment marks publish in the background; the ones it does not mark are
/// refused naming their first failing criterion that publication checks, or the missing declaration when they fail none
/// (PublishEvent's C6 is checked only after a run, RunJavaScript's variable access is not visible to the C9 check, the
/// Q8 cases, C7/C8).
/// The eight Microsoft 365 and Slack connector activities that qualify by reading stay unmarked until their background
/// runs pass (#4737).
/// </summary>
public sealed class BuiltInBackgroundAssessmentTests
{
    private static readonly Type[] Marked =
    [
        typeof(BpmnDecision)
    ];

    public static TheoryData<Type> MarkedActivities => new(Marked);

    [Theory]
    [MemberData(nameof(MarkedActivities))]
    public async Task A_marked_built_in_publishes_in_the_background(Type activityType)
    {
        var executable = await SecretBindingCompilerFixture.CompileAsync(Background(activityType, RequiredInputs(activityType)), [activityType]);

        Assert.Equal(ActivityExecutionPlacement.Background, executable.RootActivity.ExecutionPlacement);
        Assert.True(executable.RootActivity.ActivityContract!.SupportsBackgroundExecution);
    }

    [Theory]
    [InlineData(typeof(SequenceActivity), "VF-BG-001 (C1):")]
    [InlineData(typeof(Inline), "does not declare [Background]")]
    [InlineData(typeof(RunJavaScript), "VF-BG-001 (C9)")] // its body reads and writes variables by name over its session (IStepVariableSessionConsumer, spec 1222 Phase 8)
    [InlineData(typeof(WriteHttpResponse), "does not declare BackgroundExecutionSafe")]
    [InlineData(typeof(SendHttpRequest), "does not declare BackgroundExecutionSafe")]
    [InlineData(typeof(ReadLine), "does not declare [Background]")]
    [InlineData(typeof(PublishEvent), "does not declare [Background]")]
    [InlineData(typeof(TimerActivity), "does not declare [Background]")]
    [InlineData(typeof(Delay), "does not declare [Background]")]
    public async Task An_unmarked_built_in_is_refused_naming_why(Type activityType, string expected)
    {
        var refusal = await Assert.ThrowsAnyAsync<Exception>(() => SecretBindingCompilerFixture.CompileAsync(
            Background(activityType, RequiredInputs(activityType)), [activityType]));

        Assert.Contains(expected, refusal.Message, StringComparison.Ordinal);
    }

    // Spec 1252 FR-019: calling an operator-supplied library function does not make a script step eligible, and
    // nothing has to be declared for that. The refusal is Run JavaScript's own (C9).
    [Fact]
    public async Task A_Run_JavaScript_step_that_calls_a_library_function_is_refused_in_the_background()
    {
        var refusal = await Assert.ThrowsAnyAsync<Exception>(() => SecretBindingCompilerFixture.CompileAsync(
            Background(typeof(RunJavaScript), [Literal("script", "const results = { errors: [] }; acme.validateAcmeOrder({}, results); return results;")]),
            [typeof(RunJavaScript)]));

        Assert.Contains("VF-BG-001 (C9)", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_marked_Essentials_built_ins_are_exactly_the_assessed_set()
    {
        var assemblies = new[] { typeof(WriteLine).Assembly, typeof(RunJavaScript).Assembly, typeof(BpmnDecision).Assembly, typeof(SendHttpRequest).Assembly, typeof(TimerActivity).Assembly };
        var marked = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && type.IsDefined(typeof(BackgroundExecutionSafeAttribute), inherit: true))
            .Select(type => type.FullName!)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(Marked.Select(type => type.FullName!).Order(StringComparer.Ordinal).ToArray(), marked);
    }

    private static ActivityNode Background(Type activityType, IEnumerable<WorkflowArgumentState> inputs) =>
        SecretBindingCompilerFixture.Node(activityType, [.. inputs]) with { ExecutionPlacement = ActivityExecutionPlacement.Background };

    private static WorkflowArgumentState[] RequiredInputs(Type activityType) => activityType.Name switch
    {
        nameof(PublishEvent) => [Literal(nameof(PublishEvent.EventName), "Approved")],
        "Timer" => [Literal(nameof(TimerActivity.Interval), "00:01:00")],
        nameof(RunJavaScript) => [Literal("script", "return 1;")],
        _ => []
    };

    private static WorkflowArgumentState Literal(string key, string value) =>
        new(key, ArgumentValue.FromClr(JsonSerializer.SerializeToElement(value), "Literal"), null, null, null, null);
}
