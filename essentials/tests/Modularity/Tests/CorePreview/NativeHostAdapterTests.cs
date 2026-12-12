using System.Text.Json.Nodes;
using Elsa.Expressions.JavaScript.Jint.Options;
using Elsa.Expressions.JavaScript.Jint.Services;
using Elsa.Workflows.Runtime.KernelHosting;
using Kernel.Native;
using Xunit;

namespace Elsa.Modularity.Tests.CorePreview;

/// <summary>The kernel host's engines: RunJavaScript on the isolated Jint evaluator, and cron occurrences on Cronos as the old core reads them.</summary>
public sealed class NativeHostAdapterTests
{
    private static readonly JintNativeScripts Scripts = new(JintScriptEvaluators.Create(new FeatureOptions()));

    [Fact]
    public async Task A_program_sees_its_arguments_and_returns_its_value()
    {
        var value = (await Scripts.EvaluateAsync("return args.a + args.b;", new JsonObject { ["a"] = 2, ["b"] = 3 }, false, CancellationToken.None)).Value;
        Assert.Equal("5", value?.ToJsonString());
    }

    [Fact]
    public async Task A_program_without_a_value_returns_null()
    {
        var result = await Scripts.EvaluateAsync("const x = 1;", new JsonObject(), false, CancellationToken.None);
        Assert.Null(result.Value);
        Assert.False(result.Returned);
    }

    [Fact]
    public async Task A_program_that_returns_null_is_told_apart_from_one_without_a_value()
    {
        // Spec 1257: the designer's RunJavaScriptResult writes a returned null and leaves out undefined.
        var result = await Scripts.EvaluateAsync("return null;", new JsonObject(), false, CancellationToken.None);
        Assert.Null(result.Value);
        Assert.True(result.Returned);
    }

    [Fact]
    public async Task A_program_that_writes_its_arguments_changes_only_its_own_copy()
    {
        // Spec 1228: a script's args are its own copy; a change is not a write and never reaches the caller's document.
        var arguments = new JsonObject { ["a"] = 0 };
        var value = (await Scripts.EvaluateAsync("args.a = 1; return args.a;", arguments, false, CancellationToken.None)).Value;
        Assert.Equal("1", value?.ToJsonString());
        Assert.Equal(0, arguments["a"]!.GetValue<int>());
    }

    [Fact]
    public async Task An_object_value_keeps_its_fields()
    {
        var value = (await Scripts.EvaluateAsync("return { status: 'approve', count: 2 };", new JsonObject(), false, CancellationToken.None)).Value;
        Assert.Equal("approve", value?["status"]?.GetValue<string>());
        Assert.Equal("2", value?["count"]?.ToJsonString());
    }

    [Theory]
    [InlineData(false, """{"kept":1}""")]
    [InlineData(true, """{"kept":1,"missing":null}""")]
    public async Task An_undefined_member_follows_the_UndefinedAsNull_policy(bool undefinedAsNull, string expected)
    {
        // Spec 1232: without the policy an undefined member is dropped; with it the member is kept as null.
        var value = (await Scripts.EvaluateAsync("return { kept: 1, missing: undefined };", new JsonObject(), undefinedAsNull, CancellationToken.None)).Value;
        Assert.Equal(expected, value?.ToJsonString());
    }

    [Theory]
    [InlineData("return 'approve';")]
    [InlineData("return { outcome: 'approve' };")]
    [InlineData("return complete('approve');")]
    public async Task Returned_data_and_a_completion_without_outcomes_select_nothing(string script)
    {
        // Spec 1208 FR-002, FR-007, FR-008: only complete(result, outcomes) selects; the host then completes with Done.
        var result = await Scripts.EvaluateAsync(script, new JsonObject(), false, CancellationToken.None);
        Assert.Equal(NativeScriptSelection.Unspecified, result.Selection);
        Assert.Empty(result.Outcomes);
    }

    [Fact]
    public async Task A_completion_carries_its_result_and_its_outcomes()
    {
        var one = await Scripts.EvaluateAsync("return complete(args.n + 1, [args.pick]);", new JsonObject { ["n"] = 6, ["pick"] = "approve" }, false, CancellationToken.None);
        Assert.Equal((NativeScriptSelection.Named, "7", "approve"), (one.Selection, one.Value?.ToJsonString(), string.Join(",", one.Outcomes)));

        var several = await Scripts.EvaluateAsync("return complete(null, ['approve', 'reject', 'approve']);", new JsonObject(), false, CancellationToken.None);
        Assert.Equal((NativeScriptSelection.Named, "approve,reject"), (several.Selection, string.Join(",", several.Outcomes)));

        var empty = await Scripts.EvaluateAsync("return complete(1, []);", new JsonObject(), false, CancellationToken.None);
        Assert.Equal((NativeScriptSelection.Empty, "1"), (empty.Selection, empty.Value?.ToJsonString()));
    }

    [Theory]
    [InlineData("return complete(1, ['']);")]
    [InlineData("return { nested: complete(1, ['approve']) };")]
    public async Task An_invalid_completion_throws_with_its_fault_code(string script)
    {
        var invalid = await Assert.ThrowsAsync<NativeScriptCompletionException>(async () =>
            await Scripts.EvaluateAsync(script, new JsonObject(), false, CancellationToken.None));
        Assert.Equal("VF-ACT-006", invalid.Code);
    }

    [Fact]
    public void Five_fields_are_standard_cron_and_an_occurrence_is_strictly_after()
    {
        var calendar = new CronosCalendar();
        var midnight = new DateTimeOffset(2026, 11, 25, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        Assert.Equal(midnight + 60_000, calendar.Next("* * * * *", midnight));
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 9, 30, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), calendar.Next("30 9 * * *", midnight + 10 * 3_600_000));
    }

    [Fact]
    public void Six_fields_include_seconds()
    {
        var midnight = new DateTimeOffset(2026, 11, 25, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        Assert.Equal(midnight + 30_000, new CronosCalendar().Next("*/30 * * * * *", midnight));
    }

    [Fact]
    public void An_expression_that_does_not_read_is_refused()
    {
        Assert.NotNull(CronosCalendar.Error("* * *"));
        Assert.Null(CronosCalendar.Error("0 0 * * *"));
        Assert.Throws<FormatException>(() => new CronosCalendar().Next("not cron", 0));
    }
}
