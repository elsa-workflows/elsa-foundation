using Elsa.Expressions.JavaScript.Core.Contracts;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// #6794: the spec 1232 null rules on a kernel host. A typed variable with no value reads its type's default; a null
/// written to a variable or bound to an activity input that does not accept null faults the step with <c>VF-ACT-004</c>,
/// or, under DefaultOnNull, takes the type's default where it has one. acme.register-customer counts its retries in an
/// Int32 variable declared with no value.
/// </summary>
public sealed class NullPolicyKernelTests
{
    [Fact]
    public async Task An_unset_Int32_variable_reads_its_type_default()
    {
        var turn = await RunAsync(Sequence("root", SetOutput("out", "retries", VariableRead("Value", "retry-count"))), defaultOnNull: false);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("0", Output(turn, "retries"));
    }

    [Fact]
    public async Task An_unset_String_variable_stays_null()
    {
        var turn = await RunAsync(Sequence("root", SetOutput("out", "name", VariableRead("Value", "customer-name"))), defaultOnNull: false);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("null", Output(turn, "name"));
    }

    [Fact]
    public async Task A_null_set_into_an_Int32_variable_faults_the_Set()
    {
        var turn = await RunAsync(Sequence("root", Set("reset", "retry-count", Literal("Value", null)), WriteLine("after", Literal("text", "never"))),
            defaultOnNull: false);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("VF-ACT-004", turn.SubStatus);
        Assert.Contains("VF-ACT-004: Variable 'RetryCount' does not accept null.", Message(turn), StringComparison.Ordinal);
        Assert.False(Ran(turn, "after"));
    }

    [Fact]
    public async Task Under_DefaultOnNull_a_null_set_into_an_Int32_variable_writes_zero()
    {
        var turn = await RunAsync(Sequence("root",
                Set("count", "retry-count", Literal("Value", 3, "Int32")),
                Set("reset", "retry-count", Literal("Value", null)),
                SetOutput("out", "retries", VariableRead("Value", "retry-count"))),
            defaultOnNull: true);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("0", Output(turn, "retries"));
    }

    [Fact]
    public async Task Under_DefaultOnNull_a_substitution_is_recorded_on_the_steps_execution()
    {
        // Spec 1232 FR-013 (#6795): every substituting write is recorded as VF-NULL-001 on the step that wrote it.
        var turn = await RunAsync(Sequence("root", Set("reset", "retry-count", Literal("Value", null))), defaultOnNull: true, structuralJournal: true);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        var recorded = Assert.Single(Journal(turn, Native.NativeJournalKind.Warning));
        Assert.Equal(("reset", "VF-NULL-001", "Information", "Variable 'RetryCount' used its type default because DefaultOnNull is enabled."),
            (recorded.GetProperty("Node").GetString(), recorded.GetProperty("Code").GetString(), recorded.GetProperty("Severity").GetString(),
                recorded.GetProperty("Message").GetString()));
    }

    [Fact]
    public async Task A_null_set_into_a_String_variable_is_written()
    {
        var turn = await RunAsync(Sequence("root",
                Set("name", "customer-name", Literal("Value", "acme", "String")),
                Set("clear", "customer-name", Literal("Value", null)),
                SetOutput("out", "name", VariableRead("Value", "customer-name"))),
            defaultOnNull: false);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("null", Output(turn, "name"));
    }

    [Fact]
    public async Task A_null_captured_into_an_Int32_variable_faults_the_step_and_writes_nothing()
    {
        var turn = await RunAsync(Sequence("root",
                Set("count", "retry-count", Literal("Value", 3, "Int32")),
                Node("lookup", Types.RunJavaScript, [Literal("Script", "return null;", "String")], captures: [Capture("result", "RetryCount")])),
            defaultOnNull: false);

        Assert.True(turn.SubStatus == "VF-ACT-004", Message(turn));
        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Contains("Variable 'RetryCount' does not accept null.", Message(turn), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_null_bound_to_an_input_that_does_not_accept_null_faults_before_the_step_runs()
    {
        var turn = await RunAsync(Sequence("root", Node("notify", Types.PublishEvent, [Literal("EventName", null, "String")])), defaultOnNull: true);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("VF-ACT-004", turn.SubStatus);
        Assert.Contains("input 'EventName'", Message(turn), StringComparison.Ordinal);
        Assert.Contains("does not accept null", Message(turn), StringComparison.Ordinal);
        Assert.False(Ran(turn, "notify"));
    }

    [Theory]
    [InlineData(Types.If, "If", "Condition", "elsa.if.structure")]
    [InlineData(Types.While, "While", "Condition", "elsa.while.structure")]
    [InlineData(Types.For, "For", "Start", "elsa.for.structure")]
    public async Task A_null_that_an_installed_composite_does_not_accept_faults_it_or_takes_the_type_default(
        string type, string name, string input, string structure)
    {
        var step = Node("step", type, [VariableRead(input, "v-value")], Structure(structure, new { }));
        var executable = Executable(Sequence("root", step), Variable("v-value", "Value"));

        var refused = await RunInstalledAsync(executable);

        Assert.Equal(Contract.ActorStatus.Faulted, refused.Status);
        Assert.Equal("VF-ACT-004", refused.SubStatus);
        Assert.Contains($"{name}'s input '{input}' does not accept null.", Message(refused), StringComparison.Ordinal);
        Assert.DoesNotContain(Journal(refused, Native.NativeJournalKind.Started), entry => entry.GetProperty("Node").GetString() == "step");

        var defaulted = await RunInstalledAsync(WithValuePolicies(executable, new WorkflowValuePolicies(DefaultOnNull: true)));

        Assert.True(defaulted.Status == Contract.ActorStatus.Finished, Message(defaulted));
        Assert.Equal($"{name}'s input '{input}' used its type default because DefaultOnNull is enabled.",
            Assert.Single(Journal(defaulted, Native.NativeJournalKind.Warning)).GetProperty("Message").GetString());
    }

    [Fact]
    public async Task A_loop_condition_that_turns_null_faults_the_loop_when_read_again()
    {
        // Spec 1232 applies an input's null rule on every evaluation: the condition read after a pass is no exception.
        var turn = await RunRemindersAsync(defaultOnNull: false);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("VF-ACT-004", turn.SubStatus);
        Assert.Contains("While's input 'Condition' does not accept null.", Message(turn), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Under_DefaultOnNull_a_loop_condition_that_turns_null_ends_the_loop_and_is_recorded()
    {
        var turn = await RunRemindersAsync(defaultOnNull: true);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, Message(turn));
        Assert.Equal("1", Output(turn, "sent"));
        var recorded = Assert.Single(Journal(turn, Native.NativeJournalKind.Warning));
        Assert.Equal(("repeat", "VF-NULL-001", "While's input 'Condition' used its type default because DefaultOnNull is enabled."),
            (recorded.GetProperty("Node").GetString(), recorded.GetProperty("Code").GetString(), recorded.GetProperty("Message").GetString()));
    }

    [Fact]
    public async Task A_for_range_is_read_once_so_an_end_that_turns_null_is_not_checked_again()
    {
        // acme.send-batches runs one pass per batch up to a count read once at the start; the body clears the count to null.
        var root = Sequence("root",
            Node("batches", Types.For, [Literal("Start", 0, "Int32"), VariableRead("End", "v-count")], Structure("elsa.for.structure", new { body = "pass" }),
                [Slot("For.Body", Sequence("pass", Set("clear", "v-count", Literal("Value", null))))]));
        var turn = await RunInstalledAsync(Executable(root, Variable("v-count", "Count", 3)));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, Message(turn));
        Assert.Equal(3, Journal(turn, Native.NativeJournalKind.Completed).Count(entry => entry.GetProperty("Node").GetString() == "clear"));     // three passes completed, read from the range pinned at the start
        Assert.Empty(Journal(turn, Native.NativeJournalKind.Warning));
    }

    // acme.send-reminders loops while a flag is set; its body sends one reminder and clears the flag to null.
    private static Task<NativeTurn> RunRemindersAsync(bool defaultOnNull)
    {
        var root = Sequence("root",
            Node("repeat", Types.While, [VariableRead("Condition", "v-more")], Structure("elsa.while.structure", new { body = "pass" }),
                [Slot("While.Body", Sequence("pass",
                    Set("count", "v-sent", Literal("Value", 1, "Int32")),
                    Set("clear", "v-more", Literal("Value", null))))]),
            SetOutput("sent", "sent", VariableRead("value", "v-sent")));
        return RunInstalledAsync(WithValuePolicies(Executable(root, Variable("v-more", "More", true), Variable("v-sent", "Sent")),
            new WorkflowValuePolicies(DefaultOnNull: defaultOnNull)));
    }

    // Runs the composites as this host installs them, through their registrations.
    private static async Task<NativeTurn> RunInstalledAsync(WorkflowExecutable executable)
    {
        await using var services = RegisteredParallelTests.Host.BuildServices();
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null,
            activityRegistry: services.GetRequiredService<Activities.IActivityRegistry>());
        return await NativeTurn.StartAsync(new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            UseStructuralJournal = true
        }), workflow);
    }

    private static IEnumerable<JsonElement> Journal(NativeTurn turn, Native.NativeJournalKind kind) =>
        turn.Recorded.Where(entry => entry.ValueKind == JsonValueKind.Object && entry.GetProperty("Kind").GetInt32() == (int)kind);

    private static async Task<NativeTurn> RunAsync(ExecutableNode root, bool defaultOnNull, bool structuralJournal = false)
    {
        using var services = ScriptFixtureServices(new NullScripts());
        var executable = WithValuePolicies(Executable(root,
            new RuntimeVariableDeclaration("retry-count", "RetryCount", new Elsa.Primitives.Models.ValueTypeDescriptor("Int32"), Durable, null),
            new RuntimeVariableDeclaration("customer-name", "CustomerName", new Elsa.Primitives.Models.ValueTypeDescriptor("String"), Durable, null)),
            new WorkflowValuePolicies(DefaultOnNull: defaultOnNull));
        return await NativeTurn.StartAsync(MapRegisteredScript(executable, services), new FixtureNativeOptions
        {
            RunRegisteredLeaf = ScriptFixtureRunner(services), UseStructuralJournal = structuralJournal
        });
    }

    // A script engine whose every script gives null, as `return null;` does.
    private sealed class NullScripts : IJavaScriptScriptEvaluator
    {
        public ValueTask<JavaScriptScriptEvaluationResult> EvaluateAsync(JavaScriptScriptEvaluationRequest request) =>
            ValueTask.FromResult(new JavaScriptScriptEvaluationResult(null));
    }

    private static string Message(NativeTurn turn) => (string?)(turn.Output as JsonObject)?["Message"] ?? turn.Output?.ToJsonString() ?? "";

    private static string? Output(NativeTurn turn, string name) => (turn.Output as JsonObject)?[name]?.ToJsonString() ?? "null";

    private static bool Ran(NativeTurn turn, string node) =>
        turn.Recorded.Where(entry => entry.ValueKind == JsonValueKind.String).Select(entry => entry.GetString()!)
            .Any(entry => entry.StartsWith("c:", StringComparison.Ordinal) && entry.EndsWith(":" + node, StringComparison.Ordinal));
}
