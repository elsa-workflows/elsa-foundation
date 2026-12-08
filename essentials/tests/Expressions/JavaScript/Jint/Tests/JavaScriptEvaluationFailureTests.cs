using System.Text.Json;
using Acornima;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Expressions.JavaScript.Core.Exceptions;
using Elsa.Expressions.JavaScript.Jint.Services;
using Elsa.Primitives.Models;
using Jint;
using Jint.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Expressions.JavaScript.Jint.Tests;

/// <summary>
/// Both evaluators report a failure as <see cref="JavaScriptEvaluationException"/> with its position in the source the
/// author wrote, not in the text the evaluator wraps around it (#6642).
/// </summary>
public sealed class JavaScriptEvaluationFailureTests
{
    [Theory]
    [InlineData("const value = ;", 1, 15, "Unexpected token ';'")]
    [InlineData("const x = 1;\nconst value = ;", 2, 15, "Unexpected token ';'")]
    [InlineData("const x = 1;\r\nconst value = ;", 2, 15, "Unexpected token ';'")]
    // An incomplete or over-closed program fails on the wrapper's closing "})()", past the author's text. The error
    // still names what the author wrote.
    [InlineData("return 1 +", 1, 11, "Unexpected end of input")]
    [InlineData("const x = 1;\nconst y = {", 2, 12, "Unexpected end of input")]
    [InlineData("return 1; }", 1, 11, "Unexpected token '}'")]
    public async Task Script_syntax_error_reports_its_position_in_the_source(string source, int line, int column, string description)
    {
        using var provider = JintTestHost.Build();
        using var scope = provider.CreateScope();

        var exception = await Assert.ThrowsAsync<JavaScriptEvaluationException>(() => EvaluateScript(scope, source).AsTask());

        Assert.Equal((line, column), (exception.Line, exception.Column));
        Assert.Equal($"JavaScript syntax error at line {line}, column {column}: {description}", exception.Message);
        // The engine's own error for the program as the evaluator prepared it stays the inner exception.
        Assert.IsAssignableFrom<ParseErrorException>(Assert.IsType<ScriptPreparationException>(exception.InnerException).InnerException);
    }

    [Theory]
    [InlineData("throw new Error('failure');", 1, 7)]
    [InlineData("const x = 1;\nthrow new Error('failure');", 2, 7)]
    // Jint places a property read on null at the property name.
    [InlineData("const x = 1;\r\n  null.value;", 2, 8)]
    public async Task Script_runtime_error_reports_its_position_in_the_source(string source, int line, int column)
    {
        using var provider = JintTestHost.Build();
        using var scope = provider.CreateScope();
        // The same program run unwrapped, where the engine's positions are already the author's.
        var unwrapped = Assert.Throws<JavaScriptException>(() => new Engine().Evaluate(Engine.PrepareScript(source, strict: true,
            options: new ScriptPreparationOptions { ParsingOptions = new() { AllowReturnOutsideFunction = true } })));

        var exception = await Assert.ThrowsAsync<JavaScriptEvaluationException>(() => EvaluateScript(scope, source).AsTask());

        Assert.Equal((line, column), (exception.Line, exception.Column));
        Assert.Equal((unwrapped.Location.Start.Line, unwrapped.Location.Start.Column + 1), (exception.Line, exception.Column));
        Assert.Equal($"JavaScript error at line {line}, column {column}: {unwrapped.Message}", exception.Message);
        Assert.IsType<JavaScriptException>(exception.InnerException);
    }

    [Theory]
    // An expression binding is parsed inside "(\n...\n)", one line below where the author wrote it.
    [InlineData("1 +\n  nope.value", 2, 3, "JavaScript error")]
    [InlineData("const a = 1;\nreturn nope.value;", 2, 8, "JavaScript error")]
    [InlineData("const = 1;", 1, 7, "JavaScript syntax error")]
    public async Task Binding_failure_reports_its_position_in_the_source(string source, int line, int column, string kind)
    {
        using var provider = JintTestHost.Build();
        using var scope = provider.CreateScope();

        var exception = await Assert.ThrowsAsync<JavaScriptEvaluationException>(() => EvaluateBinding(scope, source).AsTask());

        Assert.Equal((line, column), (exception.Line, exception.Column));
        Assert.StartsWith($"{kind} at line {line}, column {column}: ", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Source_beyond_the_engine_nesting_limit_fails_without_a_position(bool script)
    {
        // Jint refuses syntax nested deeper than 256 levels, and a chain of 300 additions is nested that deep. The
        // failure carries no parser error, so there is no position to report.
        var source = "return " + string.Join(" + ", Enumerable.Repeat("'a'", 300)) + ";";
        using var provider = JintTestHost.Build();
        using var scope = provider.CreateScope();

        var exception = await Assert.ThrowsAsync<JavaScriptEvaluationException>(Evaluate(scope, source, script));

        Assert.Null(exception.Line);
        Assert.Null(exception.Column);
        Assert.StartsWith("JavaScript could not be parsed: ", exception.Message, StringComparison.Ordinal);
        Assert.Contains("nesting", exception.Message, StringComparison.Ordinal);
        Assert.IsType<ScriptPreparationException>(exception.InnerException);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Source_nested_deeper_than_the_stack_fails_without_a_position(bool script)
    {
        // The parser stops before the thread's stack runs out, whatever its size, by throwing
        // InsufficientExecutionStackException.
        const int depth = 100_000;
        var source = new string('(', depth) + "1" + new string(')', depth);
        using var provider = JintTestHost.Build();
        using var scope = provider.CreateScope();

        var exception = await Assert.ThrowsAsync<JavaScriptEvaluationException>(Evaluate(scope, source, script));

        Assert.Null(exception.Line);
        Assert.StartsWith("JavaScript could not be parsed: ", exception.Message, StringComparison.Ordinal);
        Assert.IsType<InsufficientExecutionStackException>(exception.GetBaseException());
    }

    [Theory]
    [InlineData(true, "return eval('('.repeat(100000) + '1' + ')'.repeat(100000));")]
    [InlineData(false, "new Function('return ' + '('.repeat(100000) + '1' + ')'.repeat(100000))()")]
    public async Task Code_built_at_runtime_nested_deeper_than_the_stack_stops_the_evaluation(bool script, string source)
    {
        using var provider = JintTestHost.Build();
        using var scope = provider.CreateScope();

        var exception = await Assert.ThrowsAsync<JavaScriptEvaluationException>(Evaluate(scope, source, script));

        Assert.Null(exception.Line);
        Assert.StartsWith("JavaScript evaluation stopped: ", exception.Message, StringComparison.Ordinal);
        Assert.IsType<InsufficientExecutionStackException>(exception.InnerException);
    }

    [Fact]
    public async Task Capability_error_reports_its_position_in_the_message()
    {
        using var provider = JintTestHost.Build();
        using var scope = provider.CreateScope();

        var exception = await Assert.ThrowsAsync<JavaScriptBindingEvaluationException>(() =>
            EvaluateBinding(scope, "const x = 1;\nreturn new Date();").AsTask());

        Assert.Equal((2, 8), (exception.Line, exception.Column));
        Assert.Contains("Original evaluator error at line 2, column 8: ", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("({ get now() { return Date.now(); } })", "Date")]
    [InlineData("({ toJSON() { return new Date(); } })", "Date")]
    public async Task Capability_reached_while_serializing_the_result_keeps_the_binding_diagnostic(string source, string capability)
    {
        using var provider = JintTestHost.Build();
        using var scope = provider.CreateScope();

        var exception = await Assert.ThrowsAsync<JavaScriptBindingEvaluationException>(() => EvaluateBinding(scope, source).AsTask());

        Assert.Contains($"ambient capability [{capability}]", exception.Message, StringComparison.Ordinal);
        Assert.Null(exception.Line);
    }

    [Fact]
    public async Task Error_inside_code_built_with_eval_has_no_position()
    {
        // Code built with eval has positions in its own text: line 3 of the eval'd string is not the author's line 3.
        using var provider = JintTestHost.Build();
        using var scope = provider.CreateScope();

        var exception = await Assert.ThrowsAsync<JavaScriptEvaluationException>(() => EvaluateScript(scope,
            "const a = 1;\nconst b = 2;\nconst c = 3;\neval('1;\\n2;\\n  null.x');").AsTask());

        Assert.Null(exception.Line);
        Assert.Null(exception.Column);
        Assert.Equal("JavaScript error: Cannot read properties of null (reading 'x')", exception.Message);
    }

    [Theory]
    [InlineData(true, "return { toJSON() { throw new Error('nope'); } };", "nope")]
    [InlineData(false, "({ toJSON() { throw new Error('nope'); } })", "nope")]
    // Jint stamps the serializer's own error with the last node the program ran: here the getter, which has returned.
    [InlineData(true, "const o = {\n  get total() { return 2; },\n};\no.self = o;\nreturn o;", "Cyclic reference detected.")]
    [InlineData(false, "({ get g() { return 1; }, b: 10n })", "Do not know how to serialize a BigInt")]
    public async Task Error_while_serializing_the_result_has_no_position(bool script, string source, string detail)
    {
        using var provider = JintTestHost.Build();
        using var scope = provider.CreateScope();

        var exception = await Assert.ThrowsAsync<JavaScriptEvaluationException>(Evaluate(scope, source, script));

        Assert.Null(exception.Line);
        Assert.Null(exception.Column);
        Assert.Equal($"JavaScript error: {detail}", exception.Message);
        Assert.IsType<JavaScriptException>(exception.InnerException);
    }

    [Theory]
    [InlineData(true, "return 10n;")]
    [InlineData(false, "10n")]
    public async Task Result_the_serializer_rejects_is_an_evaluation_failure(bool script, string source)
    {
        using var provider = JintTestHost.Build();
        using var scope = provider.CreateScope();

        var exception = await Assert.ThrowsAsync<JavaScriptEvaluationException>(Evaluate(scope, source, script));

        Assert.IsType<JavaScriptException>(exception.InnerException);
    }

    [Theory]
    // Half of a surrogate pair makes Jint's String.prototype.normalize fail with a plain ArgumentException.
    [InlineData(true, "return '\uD83D\uDE00'.slice(0, 1).normalize();")]
    [InlineData(false, "'\uD83D\uDE00'.slice(0, 1).normalize('NFC')")]
    public async Task Plain_exception_from_an_engine_builtin_is_an_evaluation_failure(bool script, string source)
    {
        using var provider = JintTestHost.Build();
        using var scope = provider.CreateScope();

        var exception = await Assert.ThrowsAsync<JavaScriptEvaluationException>(Evaluate(scope, source, script));

        Assert.StartsWith("JavaScript evaluation failed: ", exception.Message, StringComparison.Ordinal);
        Assert.IsAssignableFrom<ArgumentException>(exception.InnerException);
    }

    [Theory]
    [InlineData(true, "return { a: { b: { c: 1 } } };")]
    [InlineData(false, "({ a: { b: { c: 1 } } })")]
    public async Task Result_limit_keeps_its_own_exception(bool script, string source)
    {
        using var provider = JintTestHost.Build(feature => feature.MaxResultDepth = 2);
        using var scope = provider.CreateScope();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(Evaluate(scope, source, script));

        Assert.Contains("depth limit of 2", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Limit_failure_has_no_position()
    {
        using var provider = JintTestHost.Build(feature =>
        {
            feature.ExecutionTimeout = null;
            feature.MaxStatements = 1_000;
            feature.MaxRecursionDepth = null;
        });
        using var scope = provider.CreateScope();

        var exception = await Assert.ThrowsAsync<JavaScriptEvaluationException>(() => EvaluateScript(scope, "while (true) { }").AsTask());

        Assert.Null(exception.Line);
        Assert.Null(exception.Column);
        Assert.StartsWith("JavaScript evaluation stopped: ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Script_frame_maps_only_positions_inside_the_source()
    {
        var frame = new SourceFrame(LinesBefore: 0, ColumnsBefore: 23);

        Assert.Null(frame.Locate("abc", line: 1, column: 22));
        Assert.Equal((1, 1), frame.Locate("abc", line: 1, column: 23));
        Assert.Equal((2, 1), frame.Locate("abc\ndef", line: 2, column: 0));
        Assert.Null(frame.Locate("abc", line: 2, column: 0));
    }

    [Fact]
    public void Expression_frame_skips_the_line_before_the_source()
    {
        var frame = new SourceFrame(LinesBefore: 1, ColumnsBefore: 0);

        Assert.Null(frame.Locate("a", line: 1, column: 0));
        Assert.Equal((1, 1), frame.Locate("a", line: 2, column: 0));
        Assert.Equal((2, 5), frame.Locate("a\nbcdef", line: 3, column: 4));
        Assert.Null(frame.Locate("a\nb", line: 4, column: 0));
    }

    [Fact]
    public void Frame_counts_every_JavaScript_line_terminator()
    {
        const string source = "a\r\nb\rc\u2028d\u2029e\nf";

        Assert.Equal((6, 1), SourceFrame.None.Locate(source, line: 6, column: 0));
        Assert.Null(SourceFrame.None.Locate(source, line: 7, column: 0));
    }

    private static Func<Task> Evaluate(IServiceScope scope, string source, bool script) => script
        ? () => EvaluateScript(scope, source).AsTask()
        : () => EvaluateBinding(scope, source).AsTask();

    private static ValueTask<JsonElement?> EvaluateScript(IServiceScope scope, string source) =>
        scope.ScriptEvaluator().EvaluateAsync(new JavaScriptScriptEvaluationRequest(
            source, JsonSerializer.SerializeToElement(new { }), default));

    private static ValueTask<JsonElement> EvaluateBinding(IServiceScope scope, string source)
    {
        var definition = new ExpressionDefinition("JavaScript", source, new TypeReference("Any"),
            new Dictionary<string, ExpressionParameterBinding>(), JsonSerializer.SerializeToElement(new { }),
            ExpressionCapabilityProfiles.BindingPureV1);
        return scope.ServiceProvider.GetRequiredService<IPortableJavaScriptEvaluator>().EvaluateAsync(
            new ExpressionEvaluationRequest(definition, new Dictionary<string, JsonElement>(), null, default));
    }
}
