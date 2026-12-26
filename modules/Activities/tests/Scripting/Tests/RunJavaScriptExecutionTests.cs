using System.Text.Json;
using Elsa.Activities.Scripting.Activities;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Serialization.Core;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.Scripting.Tests;

public sealed class RunJavaScriptExecutionTests
{
    [Fact]
    public async Task Evaluates_a_program_from_explicit_args_and_returns_one_typed_result()
    {
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var activity = new RunJavaScript(scope.ServiceProvider.GetRequiredService<IJavaScriptScriptEvaluator>(), ScriptServices.Instance, ScriptServices.Instance)
        {
            Script = "return { answer: args.left + args.right };",
            Arguments = JsonSerializer.SerializeToElement(new { left = 40, right = 2 })
        };

        var transition = await ExecuteAsync(activity);

        Assert.Equal(ActivityTransitionKind.Complete, transition.Kind);
        Assert.Equal(42, Value(transition)!.Value.GetProperty("answer").GetInt32());
        Assert.Null(transition.Outcomes);
    }

    [Fact]
    public async Task Whitespace_program_completes_with_an_empty_typed_result()
    {
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var activity = new RunJavaScript(scope.ServiceProvider.GetRequiredService<IJavaScriptScriptEvaluator>(), ScriptServices.Instance, ScriptServices.Instance)
        {
            Script = "   "
        };

        var transition = await ExecuteAsync(activity);

        Assert.Equal(ActivityTransitionKind.Complete, transition.Kind);
        Assert.Null(Value(transition));
    }

    [Fact]
    public async Task Shared_statement_limit_faults_an_unbounded_program()
    {
        await using var provider = BuildProvider(maxStatements: 10_000);
        await using var scope = provider.CreateAsyncScope();
        var activity = new RunJavaScript(scope.ServiceProvider.GetRequiredService<IJavaScriptScriptEvaluator>(), ScriptServices.Instance, ScriptServices.Instance)
        {
            Script = "while (true) { }"
        };

        var transition = await ExecuteAsync(activity);

        Assert.Equal("javascript.failed", transition.Fault?.Code);
    }

    [Fact]
    public async Task Program_changes_its_arguments_locally_and_cannot_discover_workflow_hosts()
    {
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var arguments = JsonSerializer.SerializeToElement(new { order = new { total = 42 } });
        var activity = new RunJavaScript(scope.ServiceProvider.GetRequiredService<IJavaScriptScriptEvaluator>(), ScriptServices.Instance, ScriptServices.Instance)
        {
            Script = "args.order.total = 0; return [args.order.total, typeof getVariable, typeof services];",
            Arguments = arguments
        };

        var transition = await ExecuteAsync(activity);

        var result = Value(transition)!.Value;
        // Spec 1228 FR-001: args are plain, changeable values; the change is local and never reaches the pinned input.
        Assert.Equal(0, result[0].GetInt32());
        Assert.Equal("undefined", result[1].GetString());
        Assert.Equal("undefined", result[2].GetString());
        Assert.Equal(42, arguments.GetProperty("order").GetProperty("total").GetInt32());
    }

    [Theory]
    [InlineData("""["Approved",7,1.00]""", """["Approved","7","1.00"]""")]
    [InlineData("[]", "[]")]
    [InlineData("null", "null")]
    public void Possible_outcomes_round_trip_through_the_publication_collection(string authored, string expected)
    {
        var property = typeof(RunJavaScript).GetProperty(nameof(RunJavaScript.PossibleOutcomes))!;
        var target = typeof(List<string>);
        var contract = JsonConversionContract.For(target, property);
        using var literal = JsonDocument.Parse(authored);

        var names = contract.Read(literal.RootElement, target);

        if (authored != "null") Assert.IsType<List<string>>(names);
        Assert.Equal(expected, contract.Write(names, target).GetRawText());
    }

    [Fact]
    public void Possible_outcomes_refuse_non_text_non_numeric_items_at_publication()
    {
        var property = typeof(RunJavaScript).GetProperty(nameof(RunJavaScript.PossibleOutcomes))!;
        var target = typeof(List<string>);
        var contract = JsonConversionContract.For(target, property);
        using var literal = JsonDocument.Parse("[true]");

        var refused = Assert.Throws<JsonConversionException>(() => contract.Read(literal.RootElement, target));
        Assert.Equal("javascript.outcomes.invalid", refused.Code);
    }

    // Spec 1208 (S-3), User Story 1: a script selects outcomes only by returning complete(result, outcomes).

    [Fact]
    public async Task Returning_complete_with_one_name_selects_that_outcome()
    {
        var completion = await RunAsync("return complete({ id: 7 }, 'Approved');", ["Approved", "Rejected", "Audit"]);

        Assert.Equal(["Approved"], completion.Outcomes);
        Assert.Equal(7, Value(completion)!.Value.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Returning_complete_with_several_names_selects_each_once_in_order()
    {
        var completion = await RunAsync("return complete(1, ['Approved', 'Audit', 'Approved']);", ["Approved", "Rejected", "Audit"]);

        Assert.Equal(["Approved", "Audit"], completion.Outcomes);
    }

    [Theory]
    [InlineData("return complete('order');")]
    [InlineData("return complete('order', undefined);")]
    [InlineData("return 'order';")]
    public async Task Selecting_nothing_leaves_the_selection_unspecified(string script)
    {
        var completion = await RunAsync(script, ["Approved"]);

        Assert.Null(completion.Outcomes);
        Assert.Equal("order", Value(completion)!.Value.GetString());
    }

    [Fact]
    public async Task Returning_complete_with_an_empty_array_is_an_explicitly_empty_selection()
    {
        var completion = await RunAsync("return complete('kept', []);", ["Approved"]);

        Assert.Empty(completion.Outcomes!);
        Assert.Equal("kept", Value(completion)!.Value.GetString());
    }

    /// <summary>US1 scenario 5 and FR-008: returned data is the result only; it never selects an outcome (#1114 is gone).</summary>
    [Theory]
    [InlineData("return 'Approved';")]
    [InlineData("return 404;")]
    [InlineData("return { result: 'x', outcomes: ['Approved'] };")]
    public async Task A_returned_value_never_selects_an_outcome(string script)
    {
        var completion = await RunAsync(script, ["Approved", "404"]);

        Assert.Null(completion.Outcomes);
    }

    [Fact]
    public async Task A_completion_returned_from_a_nested_function_selects()
    {
        var completion = await RunAsync(
            "function decide(order) { return complete(order, 'Rejected'); } return decide(args.total);",
            ["Approved", "Rejected"]);

        Assert.Equal(["Rejected"], completion.Outcomes);
        Assert.Equal(250, Value(completion)!.Value.GetInt32());
    }

    [Fact]
    public async Task Calling_complete_without_returning_it_changes_nothing()
    {
        var completion = await RunAsync("complete('ignored', 'Approved'); complete(null, null); return 'data';", ["Approved"]);

        Assert.Null(completion.Outcomes);
        Assert.Equal("data", Value(completion)!.Value.GetString());
    }

    [Fact]
    public async Task Outcomes_are_snapshotted_when_complete_is_called()
    {
        var completion = await RunAsync("const o = ['Approved']; const c = complete(1, o); o.push('Audit'); return c;", ["Approved", "Audit"]);

        Assert.Equal(["Approved"], completion.Outcomes);
    }

    /// <summary>FR-007a: a completion value counts only as the top-level returned value; nested in data it faults.</summary>
    [Theory]
    [InlineData("return { wrapped: complete(1, 'Approved') };")]
    [InlineData("return [complete(1)];")]
    [InlineData("return complete(complete(1, 'Approved'), 'Approved');")]
    public async Task A_nested_completion_value_faults_with_VF_ACT_006(string script)
    {
        var fault = await FaultAsync(script, ["Approved"]);

        Assert.Equal("VF-ACT-006", fault.Code);
    }

    /// <summary>FR-007b: outcomes are omitted, undefined, a name or an array of names; anything else faults.</summary>
    [Theory]
    [InlineData("return complete(1, null);")]
    [InlineData("return complete(1, 7);")]
    [InlineData("return complete(1, { name: 'Approved' });")]
    [InlineData("return complete(1, ['Approved', 7]);")]
    [InlineData("return complete(1, '  ');")]
    [InlineData("return complete(1, ['']);")]
    public async Task Invalid_outcomes_fault_with_VF_ACT_006(string script)
    {
        var fault = await FaultAsync(script, ["Approved"]);

        Assert.Equal("VF-ACT-006", fault.Code);
    }

    /// <summary>
    /// FR-007b: an undefined result follows the same boundary rule as a plain <c>return undefined</c>. Spec 1216 (S-2)
    /// has not introduced the undefined policies on this branch yet, so both read as no result today.
    /// </summary>
    [Theory]
    [InlineData("return complete(undefined, 'Approved');")]
    [InlineData("return complete();")]
    public async Task An_undefined_result_is_read_like_return_undefined(string script)
    {
        var plain = await RunAsync("return undefined;", ["Approved"]);
        var completion = await RunAsync(script, ["Approved"]);

        Assert.Equal(Value(plain).HasValue, Value(completion).HasValue);
        Assert.Null(Value(completion));
    }

    /// <summary>US1 scenario 6 / FR-005: a fault after selecting discards the selection; nothing is completed.</summary>
    [Fact]
    public async Task A_fault_after_selecting_completes_nothing()
    {
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var activity = new RunJavaScript(scope.ServiceProvider.GetRequiredService<IJavaScriptScriptEvaluator>(), ScriptServices.Instance, ScriptServices.Instance)
        {
            Script = "const c = complete(1, 'Approved'); throw new Error('boom');",
            PossibleOutcomes = ["Approved"]
        };

        var transition = await ExecuteAsync(activity);

        Assert.Equal(ActivityTransitionKind.Fault, transition.Kind);
        Assert.Equal("javascript.failed", transition.Fault?.Code);
        Assert.Null(transition.Outcomes);
    }

    [Fact]
    public async Task Complete_cannot_be_reassigned_by_the_script()
    {
        var completion = await RunAsync("try { complete = () => 1; } catch { } return complete(2, 'Approved');", ["Approved"]);

        Assert.Equal(["Approved"], completion.Outcomes);
    }

    private static async Task<ActivityTransition> RunAsync(
        string script,
        ICollection<string>? possibleOutcomes)
    {
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var activity = new RunJavaScript(scope.ServiceProvider.GetRequiredService<IJavaScriptScriptEvaluator>(), ScriptServices.Instance, ScriptServices.Instance)
        {
            Script = script,
            Arguments = JsonSerializer.SerializeToElement(new { total = 250 }),
            PossibleOutcomes = possibleOutcomes
        };

        var transition = await ExecuteAsync(activity);
        Assert.Equal(ActivityTransitionKind.Complete, transition.Kind);
        return transition;
    }

    private static JsonElement? Value(ActivityTransition transition) =>
        transition.Result!.Value.TryGetProperty("value", out var value) ? value : null;

    private static async Task<ActivityFault> FaultAsync(string script, ICollection<string>? possibleOutcomes)
    {
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var activity = new RunJavaScript(scope.ServiceProvider.GetRequiredService<IJavaScriptScriptEvaluator>(), ScriptServices.Instance, ScriptServices.Instance)
        {
            Script = script,
            PossibleOutcomes = possibleOutcomes
        };

        return (await ExecuteAsync(activity)).Fault!;
    }

    private static ValueTask<ActivityTransition> ExecuteAsync(RunJavaScript activity) =>
        ((IActivity)activity).ExecuteAsync(new("run", "script", "-", 1, "effect"));

    private static ServiceProvider BuildProvider(int? maxStatements = null)
    {
        var services = new ServiceCollection();
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        services.AddMemoryCache();
        if (maxStatements is not null)
        {
            services.Configure<Elsa.Expressions.JavaScript.Jint.Options.FeatureOptions>(options =>
                options.MaxStatements = maxStatements.Value);
        }

        return services.BuildServiceProvider();
    }
}

/// <summary>What the engine gives an invocation. A warning no test expects fails it.</summary>
internal sealed class ScriptServices : IActivityExecutionSettings, IExecutionWarningSink
{
    public static ScriptServices Instance { get; } = new();
    public bool UndefinedAsNull => true;
    public void Report(ExecutionWarning warning) => Assert.Fail($"Unexpected warning {warning.Code}.");
}
