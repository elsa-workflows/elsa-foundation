using System.Text.Json;
using System.Text.Json.Nodes;
using CShells.Features;
using Elsa.Expressions;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Expressions.Liquid;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Engine.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// Host-evaluated expressions on the engine host: JavaScript and Liquid through the shell's portable evaluator, in one
/// service scope per session. A variable the source names is a parameter; only an expression marked with a computed
/// or opaque read gets a lookup over its candidates.
/// </summary>
public sealed class PortableNativeExpressionsTests
{
    private static readonly IReadOnlyDictionary<string, JsonNode?> None = new Dictionary<string, JsonNode?>();

    [Fact]
    public async Task JavaScript_reads_its_parameters_as_args()
    {
        await using var session = Open(out _);
        var value = session.Evaluate(new HostExpression("JavaScript", "args.a + args.b", "Int32", null), new Dictionary<string, JsonNode?> { ["a"] = 2, ["b"] = 3 }, None);
        Assert.Equal("5", value?.ToJsonString());
    }

    [Fact]
    public async Task A_named_variable_is_read_from_its_pinned_parameter_and_never_from_the_visible_variables()
    {
        // Publication pins a variable the source names as the parameter variables.<name> (spec 1222 FR-003). An
        // expression without a marker gets no lookup (FR-013), so the visible variables do not reach it.
        await using var session = Open(out _);
        var visible = new Dictionary<string, JsonNode?> { ["count"] = 5 };
        var named = new HostExpression("JavaScript", "variables.count + 1", "Int32", null);
        Assert.Equal("42", session.Evaluate(named, new Dictionary<string, JsonNode?> { ["variables.count"] = 41 }, visible)?.ToJsonString());
        Assert.ThrowsAny<Exception>(() => session.Evaluate(named, None, visible));
    }

    /// <summary>
    /// Publishing pins a literal variable read as a parameter keyed <c>variables.&lt;name&gt;</c> (spec 1222 FR-003), and
    /// Native resolves it like every other parameter. The script reads it under the variables root, not under args.
    /// </summary>
    [Fact]
    public async Task A_pinned_variable_read_is_served_under_the_variables_root()
    {
        await using var session = Open(out _);
        var pinned = new Dictionary<string, JsonNode?> { ["variables.count"] = 5, ["step"] = 2 };
        Assert.Equal("7", session.Evaluate(new HostExpression("JavaScript", "variables.count + args.step", "Int32", null), pinned, None)?.ToJsonString());
        Assert.Equal("7", session.Evaluate(new HostExpression("JavaScript", "getVariable('count') + args.step", "Int32", null), pinned, None)?.ToJsonString());
        Assert.Equal("true", session.Evaluate(new HostExpression("JavaScript", "args.count === undefined", "Boolean", null), pinned, None)?.ToJsonString());
        Assert.Equal("Hello Ada", session.Evaluate(new HostExpression("Liquid", "Hello {{ variables.name }}", "String", null),
            new Dictionary<string, JsonNode?> { ["variables.name"] = "Ada" }, None)?.GetValue<string>());
    }

    [Fact]
    public async Task Only_a_marked_expression_gets_the_lookup()
    {
        var visible = new Dictionary<string, JsonNode?> { ["count"] = 5, ["unrelated"] = new string('x', 100_000) };
        var evaluator = new RecordingEvaluator();
        await using var provider = new ServiceCollection().AddSingleton<IPortableExpressionEvaluator>(evaluator).BuildServiceProvider();
        await using var session = new PortableNativeExpressions(() => (provider, new Lifetime())).Open(CancellationToken.None);
        session.Evaluate(new HostExpression("JavaScript", "variables[name]", "Object", null), None, visible);
        Assert.Null(evaluator.Candidates);
        session.Evaluate(new HostExpression("JavaScript", "variables[name]", "Object", null) { VariableReads = [new("count", "count")] }, None, visible);
        Assert.Equal(new[] { "count" }, evaluator.Candidates);
    }

    [Fact]
    public async Task A_computed_read_is_served_from_the_candidates_by_the_name_the_script_asks_for()
    {
        // Spec 1222 FR-008. The candidate's name is what the script asks for; its variable is the one visible to the node.
        var warnings = new Warnings();
        await using var session = Open(out _, warnings);
        var visible = new Dictionary<string, JsonNode?> { ["count"] = 5, ["order-1"] = new JsonObject { ["id"] = "o-7" }, ["unset"] = null, ["hidden"] = "no" };
        var reads = new HostVariableRead[] { new("count", "count"), new("order", "order-1"), new("unset", "unset"), new("gone", "gone") };
        JsonNode? Read(string text, string key, string type = "Object") =>
            session.Evaluate(new HostExpression("JavaScript", text, type, null) { VariableReads = reads }, new Dictionary<string, JsonNode?> { ["key"] = key }, visible);

        Assert.Equal("6", Read("variables[args.key] + 1", "count", "Int32")?.ToJsonString());
        Assert.Equal("o-7", Read("getVariable(args.key).id", "order", "String")?.GetValue<string>());
        // A declared variable with no value reads null (FR-006), also one the frame holds no entry for.
        Assert.Equal("true", Read("variables[args.key] === null", "unset", "Boolean")?.ToJsonString());
        Assert.Equal("true", Read("variables[args.key] === null", "gone", "Boolean")?.ToJsonString());
        Assert.Equal("""["count","order","unset","gone"]""", Read("Object.keys(variables)", "count")?.ToJsonString());
        Assert.Empty(warnings.Reported);

        // A visible variable that is no candidate is not readable: the name is missing, as for any other name (FR-011).
        Assert.Equal("undefined", Read("typeof variables[args.key]", "hidden", "String")?.GetValue<string>());
        Assert.Equal("undefined", Read("typeof variables[args.key]", "nowhere", "String")?.GetValue<string>());
        Assert.Equal(["VF-READ-001", "VF-READ-001"], warnings.Reported.Select(warning => warning.Code));
        Assert.Contains("'hidden'", warnings.Reported[0].Message, StringComparison.Ordinal);
        Assert.Equal("nowhere", warnings.Reported[1].Details!["variable"]);
        Assert.DoesNotContain("no", warnings.Reported.SelectMany(warning => warning.Details!.Values));
    }

    [Fact]
    public async Task What_the_evaluator_reports_is_recorded_on_the_step_in_its_protected_form()
    {
        // An expression does not tell whether a value it read is protected, so only the form that names no member is kept.
        var evaluator = new ReportingEvaluator(
            new ExecutionWarning("VF-LIB-001", "Library used.", ExecutionWarningSeverity.Information, new Dictionary<string, string> { ["namespace"] = "acme" }),
            new ExecutionWarning("VF-PREC-002", "At args.order.id.", Details: new Dictionary<string, string> { ["paths"] = "args.order.id" })
            {
                ProtectedForm = new ExecutionWarning("VF-PREC-002", "At args.", Details: new Dictionary<string, string> { ["paths"] = "args" })
            });
        await using var provider = new ServiceCollection().AddSingleton<IPortableExpressionEvaluator>(evaluator).BuildServiceProvider();
        await using var session = new PortableNativeExpressions(() => (provider, new Lifetime())).Open(CancellationToken.None);
        var recorded = new List<NativeWarning>();

        session.Evaluate(new HostExpression("JavaScript", "acme.label()", "Object", null) { Warn = recorded.Add }, None, None);

        Assert.Equal([("VF-LIB-001", true, "acme"), ("VF-PREC-002", false, "args")],
            recorded.Select(warning => (warning.Code, warning.Information, Assert.Single(warning.Details!).Value)));
    }

    [Fact]
    public async Task Liquid_reads_a_candidate_through_the_lookup()
    {
        await using var session = Open(out _);
        var visible = new Dictionary<string, JsonNode?> { ["count"] = 5 };
        var marked = new HostExpression("Liquid", "{{ variables[key] }}", "String", null) { VariableReads = [new("count", "count")] };
        Assert.Equal("5", session.Evaluate(marked, new Dictionary<string, JsonNode?> { ["key"] = "count" }, visible)?.GetValue<string>());
    }

    [Fact]
    public async Task A_refused_candidate_faults_only_when_read_and_also_when_the_script_catches_the_error()
    {
        // Spec 1222 FR-017 and FR-017a: a computed read that reaches a variable the script may not have faults the
        // step, and the fault is kept on the host side, so a script that catches the error still fails. On this host
        // that is a variable the mapper does not map, such as that of a container elsewhere.
        var warnings = new Warnings();
        await using var session = Open(out _, warnings);
        const string unmapped = "Variable 'scratch' is not a variable of a container around this activity.";
        var reads = new HostVariableRead[] { new("count", "count"), new("scratch", null, unmapped) };
        var visible = new Dictionary<string, JsonNode?> { ["count"] = 5, ["scratch"] = "kept in memory" };
        JsonNode? Read(string text, string key) =>
            session.Evaluate(new HostExpression("JavaScript", text, "Object", null) { VariableReads = reads }, new Dictionary<string, JsonNode?> { ["key"] = key }, visible);

        Assert.Equal("5", Read("variables[args.key]", "count")?.ToJsonString());
        foreach (var text in new[] { "variables[args.key]", "(() => { try { return variables[args.key]; } catch { return 'caught'; } })()" })
        {
            var refused = Assert.ThrowsAny<Exception>(() => Read(text, "scratch"));
            Assert.Contains("'scratch'", refused.ToString(), StringComparison.Ordinal);
            Assert.Contains("not a variable of a container around this activity", refused.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("kept in memory", refused.ToString(), StringComparison.Ordinal);
        }
        // A failed evaluation reports no warning for the names it missed, also when the script caught the refused read
        // and returned a value.
        Assert.ThrowsAny<Exception>(() => Read("(() => { try { variables[args.key]; } catch { } return variables['nowhere'] === undefined; })()", "scratch"));
        Assert.Empty(warnings.Reported);
    }

    [Fact]
    public async Task Liquid_renders_its_parameters_and_normalizes_by_result_type()
    {
        await using var session = Open(out _);
        Assert.Equal("Hello Ada", session.Evaluate(new HostExpression("Liquid", "Hello {{ name }}", "String", null), new Dictionary<string, JsonNode?> { ["name"] = "Ada" }, None)?.GetValue<string>());
        Assert.True(session.Evaluate(new HostExpression("Liquid", "{{ approved }}", "Boolean", null), new Dictionary<string, JsonNode?> { ["approved"] = true }, None)?.GetValue<bool>());
    }

    [Fact]
    public async Task A_null_result_is_null_and_an_expression_without_a_result_type_is_refused()
    {
        await using var session = Open(out _);
        Assert.Null(session.Evaluate(new HostExpression("JavaScript", "null", "Object", null), None, None));
        Assert.Throws<InvalidOperationException>(() => session.Evaluate(new HostExpression("JavaScript", "1", null, null), None, None));
    }

    [Fact]
    public async Task An_undefined_result_follows_the_UndefinedAsNull_policy()
    {
        // Spec 1232: an undefined binding result fails with VF-UNDEF-001 unless the workflow records UndefinedAsNull.
        await using var session = Open(out _);
        var parameters = new Dictionary<string, JsonNode?> { ["order"] = new JsonObject() };
        var undefined = new HostExpression("JavaScript", "args.order?.missing", "Object", null);
        var failure = Assert.ThrowsAny<Exception>(() => session.Evaluate(undefined, parameters, None));
        Assert.Contains("VF-UNDEF-001", failure.ToString());
        Assert.Null(session.Evaluate(undefined with { UndefinedAsNull = true }, parameters, None));
    }

    [Theory]
    [InlineData(false, """{"kept":1}""")]
    [InlineData(true, """{"kept":1,"missing":null}""")]
    public async Task An_undefined_member_follows_the_UndefinedAsNull_policy(bool undefinedAsNull, string expected)
    {
        await using var session = Open(out _);
        var member = new HostExpression("JavaScript", "({ kept: 1, missing: undefined })", "Object", null) { UndefinedAsNull = undefinedAsNull };
        Assert.Equal(expected, session.Evaluate(member, None, None)?.ToJsonString());
    }

    [Fact]
    public async Task An_unknown_language_or_a_throwing_expression_throws()
    {
        await using var session = Open(out _);
        Assert.ThrowsAny<Exception>(() => session.Evaluate(new HostExpression("Python", "1", "Object", null), None, None));
        Assert.ThrowsAny<Exception>(() => session.Evaluate(new HostExpression("JavaScript", "missing.x", "Object", null), None, None));
    }

    [Fact]
    public async Task A_session_disposes_its_scope()
    {
        var session = Open(out var lifetime);
        session.Evaluate(new HostExpression("JavaScript", "1", "Int32", null), None, None);
        Assert.False(lifetime.Disposed);
        await session.DisposeAsync();
        Assert.True(lifetime.Disposed);
    }

    [Fact]
    public async Task An_evaluation_that_does_not_complete_synchronously_throws()
    {
        var services = new ServiceCollection().AddSingleton<IPortableExpressionEvaluator>(new PendingEvaluator()).BuildServiceProvider();
        await using var session = new PortableNativeExpressions(() => (services, new Lifetime())).Open(CancellationToken.None);
        var refused = Assert.Throws<InvalidOperationException>(() => session.Evaluate(new HostExpression("JavaScript", "1", "Object", null), None, None));
        Assert.Contains("did not complete synchronously", refused.Message, StringComparison.Ordinal);
    }

    private static INativeExpressionSession Open(out Lifetime lifetime, IExecutionWarningSink? warnings = null)
    {
        var services = new ServiceCollection();
        new ExpressionProbeFeature().ConfigureServices(services);
        var provider = services.BuildServiceProvider();
        var scope = provider.CreateAsyncScope();
        var tracked = lifetime = new Lifetime(scope);
        return new PortableNativeExpressions(() => (scope.ServiceProvider, tracked), warnings).Open(CancellationToken.None);
    }

    [ShellFeature("WorkbenchExpressionProbe")]
    public sealed class ExpressionProbeFeature : IShellFeature
    {
        public void ConfigureServices(IServiceCollection services)
        {
            new ExpressionsFeature().ConfigureServices(services);
            new JavaScriptFeature().ConfigureServices(services);
            new JintFeature().ConfigureServices(services);
            new LiquidExpressionsFeature().ConfigureServices(services);
        }
    }

    private sealed class Lifetime(IAsyncDisposable? inner = null) : IAsyncDisposable
    {
        public bool Disposed { get; private set; }

        public async ValueTask DisposeAsync()
        {
            Disposed = true;
            if (inner is not null) await inner.DisposeAsync();
        }
    }

    private sealed class Warnings : IExecutionWarningSink
    {
        public List<ExecutionWarning> Reported { get; } = [];
        public void Report(ExecutionWarning warning) => Reported.Add(warning);
    }

    private sealed class RecordingEvaluator : IPortableExpressionEvaluator
    {
        /// <summary>The names the request's lookup serves, or null when the request has no lookup.</summary>
        public IReadOnlyList<string>? Candidates { get; private set; }

        public ValueTask<JsonElement> EvaluateAsync(ExpressionEvaluationRequest request)
        {
            Candidates = request.VariableReader?.CandidateNames;
            return ValueTask.FromResult(JsonSerializer.SerializeToElement<object?>(null));
        }
    }

    private sealed class ReportingEvaluator(params ExecutionWarning[] warnings) : IPortableExpressionEvaluator
    {
        public ValueTask<JsonElement> EvaluateAsync(ExpressionEvaluationRequest request)
        {
            foreach (var warning in warnings) request.Warnings?.Report(warning);
            return ValueTask.FromResult(JsonSerializer.SerializeToElement<object?>(null));
        }
    }

    private sealed class PendingEvaluator : IPortableExpressionEvaluator
    {
        public async ValueTask<JsonElement> EvaluateAsync(ExpressionEvaluationRequest request)
        {
            await Task.Delay(50);
            return JsonSerializer.SerializeToElement(1);
        }
    }

}
