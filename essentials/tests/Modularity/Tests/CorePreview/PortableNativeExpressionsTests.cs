using System.Text.Json;
using System.Text.Json.Nodes;
using CShells.Features;
using Elsa.Expressions;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Expressions.Liquid;
using Elsa.Workflows.Runtime.KernelHosting;
using Kernel.Native;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Modularity.Tests.CorePreview;

/// <summary>
/// Host-evaluated expressions on the kernel host: JavaScript and Liquid through the shell's portable evaluator, in one
/// service scope per session, with JavaScript seeing only the visible variables its source names.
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
    public async Task JavaScript_reads_the_visible_variables_it_names()
    {
        await using var session = Open(out _);
        var visible = new Dictionary<string, JsonNode?> { ["count"] = 5, ["order"] = new JsonObject { ["id"] = "o-7" } };
        Assert.Equal("6", session.Evaluate(new HostExpression("JavaScript", "variables.count + 1", "Int32", null), None, visible)?.ToJsonString());
        Assert.Equal("o-7", session.Evaluate(new HostExpression("JavaScript", "getVariable('order').id", "String", null), None, visible)?.GetValue<string>());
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
    public async Task Only_the_variables_a_source_names_are_passed_and_a_computed_access_passes_all()
    {
        var visible = new Dictionary<string, JsonNode?> { ["count"] = 5, ["keepGoing"] = true, ["unrelated"] = new string('x', 100_000) };
        var evaluator = new RecordingEvaluator();
        await using var provider = new ServiceCollection().AddSingleton<IPortableExpressionEvaluator>(evaluator).BuildServiceProvider();
        await using var session = new PortableNativeExpressions(() => (provider, new Lifetime())).Open(CancellationToken.None);
        session.Evaluate(new HostExpression("JavaScript", "variables.count > 0 && getVariable('keepGoing')", "Object", null), None, visible);
        Assert.Equal(["count", "keepGoing"], evaluator.AmbientVariables!.Keys.Order());
        // There is no generated getX() accessor (ADR 0089 decision 6), so that spelling names no variable.
        session.Evaluate(new HostExpression("JavaScript", "getKeepGoing()", "Object", null), None, visible);
        Assert.Empty(evaluator.AmbientVariables!);
        session.Evaluate(new HostExpression("JavaScript", "1 + 1", "Object", null), None, visible);
        Assert.Empty(evaluator.AmbientVariables!);
        session.Evaluate(new HostExpression("JavaScript", "variables[name]", "Object", null), None, visible);
        Assert.Equal(3, evaluator.AmbientVariables!.Count);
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

    private static INativeExpressionSession Open(out Lifetime lifetime)
    {
        var services = new ServiceCollection();
        new ExpressionProbeFeature().ConfigureServices(services);
        var provider = services.BuildServiceProvider();
        var scope = provider.CreateAsyncScope();
        var tracked = lifetime = new Lifetime(scope);
        return new PortableNativeExpressions(() => (scope.ServiceProvider, tracked)).Open(CancellationToken.None);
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

    private sealed class RecordingEvaluator : IPortableExpressionEvaluator
    {
        public IReadOnlyDictionary<string, JsonElement>? AmbientVariables { get; private set; }

        public ValueTask<JsonElement> EvaluateAsync(ExpressionEvaluationRequest request)
        {
            // The request's reader serves exactly the variables the source references (spec 1222 FR-008); none, no reader.
            AmbientVariables = request.VariableReader is { } reader
                ? reader.CandidateNames.ToDictionary(name => name, name => reader.Read(name).Value, StringComparer.Ordinal)
                : new Dictionary<string, JsonElement>(StringComparer.Ordinal);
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
