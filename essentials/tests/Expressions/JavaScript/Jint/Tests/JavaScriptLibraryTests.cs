using System.Text.Json;
using CShells.Lifecycle;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Expressions.JavaScript.Core.Exceptions;
using Elsa.Expressions.JavaScript.Jint.Options;
using Elsa.Expressions.JavaScript.Jint.Services;
using Elsa.Primitives.Models;
using Jint.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa.Expressions.JavaScript.Jint.Tests;

/// <summary>
/// Spec 1252: an operator-supplied JavaScript library. Its top-level functions are callable from an input binding and
/// from a script as <c>&lt;namespace&gt;.&lt;function&gt;</c>, run in the caller's engine on the caller's objects, and a library
/// that cannot be used fails the start with the reason.
/// </summary>
public sealed class JavaScriptLibraryTests
{
    // An Elsa 3 script file, used unchanged: validateAcmeOrder calls acmeValueAt of the same file by its bare name.
    private const string AcmeLibrary = """
        function acmeValueAt(order, path) {
          return order[path];
        }

        function validateAcmeOrder(order, results) {
          if (!acmeValueAt(order, "id")) results.errors.push({ path: "id", message: "missing" });
        }
        """;

    // ---- callable from both surfaces, by reference (US1, FR-007, FR-008, FR-010) ----

    [Fact]
    public async Task A_library_function_changes_the_callers_object_in_a_binding_and_in_a_script()
    {
        var (binding, script, _) = await BothAsync(
            "(() => { const results = { errors: [] }; acme.validateAcmeOrder({}, results); return results.errors; })()",
            Text(AcmeLibrary));

        foreach (var errors in new[] { binding, script })
        {
            var error = Assert.Single(errors.EnumerateArray());
            Assert.Equal("id", error.GetProperty("path").GetString());
            Assert.Equal("missing", error.GetProperty("message").GetString());
        }
    }

    [Fact]
    public async Task A_valid_order_gets_no_error_so_the_bare_call_inside_the_library_ran()
    {
        var (binding, script, _) = await BothAsync(
            "(() => { const results = { errors: [] }; acme.validateAcmeOrder({ id: 7 }, results); return results.errors.length; })()",
            Text(AcmeLibrary));

        Assert.Equal(0, binding.GetInt32());
        Assert.Equal(0, script.GetInt32());
    }

    [Fact]
    public async Task A_library_given_as_a_file_behaves_as_one_given_as_text()
    {
        var directory = Directory.CreateTempSubdirectory("elsa-js-library-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "acme-functions.js"), AcmeLibrary);
            var (binding, _, _) = await BothAsync(
                "(() => { const results = { errors: [] }; acme.validateAcmeOrder({}, results); return results.errors.length; })()",
                new JavaScriptLibraryOptions { Namespace = "acme", Path = Path.Combine(directory.FullName, "acme-functions.js") });

            Assert.Equal(1, binding.GetInt32());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_relative_path_resolves_against_the_base_directory()
    {
        var directory = Directory.CreateTempSubdirectory("elsa-js-library-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "acme-functions.js"), AcmeLibrary);
            var libraries = JavaScriptLibraries.Load(
                [new JavaScriptLibraryOptions { Namespace = "acme", Path = "acme-functions.js" }], directory.FullName);

            var library = Assert.Single(libraries.All);
            Assert.Equal(["acmeValueAt", "validateAcmeOrder"], library.Functions);
            Assert.Equal("acme-functions.js", library.Source);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task The_object_a_library_function_returns_is_the_one_it_built()
    {
        var (binding, script, _) = await BothAsync(
            "(() => { const made = acme.make(); made.items.push(2); return acme.last() === made && made.items.length === 2; })()",
            Text("function make() { return acme.keep({ items: [1] }); } function keep(value) { keep.last = value; return value; } function last() { return keep.last; }"));

        Assert.True(binding.GetBoolean());
        Assert.True(script.GetBoolean());
    }

    [Fact]
    public async Task A_library_function_calls_a_registered_host_function_and_a_built_in()
    {
        var (binding, script, _) = await BothAsync(
            "acme.rated('nl')",
            Text("function rated(code) { return acme.lookupRate(code) + ':' + newGuid().length; }"),
            services => services.AddSingleton(new JavaScriptHostFunctionDeclaration(
                "acme.lookupRate", call => JsonSerializer.SerializeToElement(call.Arguments[0].GetString() + "-21"))));

        Assert.Equal("nl-21:36", binding.GetString());
        Assert.Equal("nl-21:36", script.GetString());
    }

    [Fact]
    public async Task A_library_function_of_one_library_calls_another_library_by_its_full_name()
    {
        var (binding, _, _) = await BothAsync(
            "acme.doubled(4)",
            [Text("function doubled(n) { return util.twice(n); }"), Text("function twice(n) { return n * 2; }", "util")]);

        Assert.Equal(8, binding.GetInt32());
    }

    [Fact]
    public async Task A_library_function_passed_as_a_value_is_an_ordinary_function()
    {
        var (binding, script, _) = await BothAsync("[1, 2, 3].map(acme.twice)", Text("function twice(n) { return n * 2; }"));

        Assert.Equal("[2,4,6]", binding.GetRawText());
        Assert.Equal("[2,4,6]", script.GetRawText());
    }

    [Fact]
    public async Task A_script_cannot_replace_a_library_function_or_extend_the_namespace()
    {
        var (binding, script, _) = await BothAsync(
            "(() => { const out = []; try { acme.twice = () => 0; } catch (e) { out.push(e.name); } try { acme.other = 1; } catch (e) { out.push(e.name); } out.push(acme.twice(2)); return out; })()",
            Text("function twice(n) { return n * 2; }"));

        Assert.Equal("""["TypeError","TypeError",4]""", binding.GetRawText());
        Assert.Equal("""["TypeError","TypeError",4]""", script.GetRawText());
    }

    [Fact]
    public async Task A_library_function_is_not_a_global_under_its_bare_name()
    {
        var (binding, script, _) = await BothAsync("typeof twice + ':' + typeof acme.twice", Text("function twice(n) { return n * 2; }"));

        Assert.Equal("undefined:function", binding.GetString());
        Assert.Equal("undefined:function", script.GetString());
    }

    [Fact]
    public async Task Nothing_carries_over_from_one_evaluation_to_the_next()
    {
        await using var provider = Build([Text("function count() { count.calls = (count.calls || 0) + 1; return count.calls; }")]);
        await using var scope = provider.CreateAsyncScope();

        var first = await EvaluateBindingAsync(scope, "acme.count() + acme.count()");
        var second = await EvaluateBindingAsync(scope, "acme.count()");

        Assert.Equal(3, first.GetInt32());
        Assert.Equal(1, second.GetInt32());
    }

    [Fact]
    public async Task A_library_shares_its_namespace_with_registered_host_functions()
    {
        var (binding, _, _) = await BothAsync(
            "acme.twice(acme.three())",
            Text("function twice(n) { return n * 2; }"),
            services => services.AddSingleton(new JavaScriptHostFunctionDeclaration("acme.three", _ => JsonSerializer.SerializeToElement(3))));

        Assert.Equal(6, binding.GetInt32());
    }

    [Fact]
    public async Task A_library_function_that_loops_meets_the_callers_statement_limit()
    {
        await using var provider = Build([Text("function spin() { while (true) { } }")], configureFeature: feature => feature.MaxStatements = 1000);
        await using var scope = provider.CreateAsyncScope();

        // The same failure a loop in the expression itself gives: the library's statements count as the caller's.
        var own = await Record.ExceptionAsync(async () => await EvaluateBindingAsync(scope, "(() => { while (true) { } })()"));
        var library = await Record.ExceptionAsync(async () => await EvaluateBindingAsync(scope, "acme.spin()"));

        Assert.NotNull(own);
        Assert.NotNull(library);
        Assert.Equal(own.GetType(), library.GetType());
        Assert.Equal(own.Message, library.Message);
    }

    [Fact]
    public async Task A_library_function_that_throws_gives_the_script_an_ordinary_error()
    {
        var (binding, _, _) = await BothAsync(
            "(() => { try { acme.fail(); } catch (e) { return e.message; } })()",
            Text("function fail() { throw new Error('acme said no'); }"));

        Assert.Equal("acme said no", binding.GetString());
    }

    [Fact]
    public void An_evaluator_composed_outside_a_shell_takes_its_libraries_from_the_options()
    {
        var options = new FeatureOptions { Libraries = [Text("function twice(n) { return n * 2; }")] };
        var evaluator = JintScriptEvaluators.Create(options);

        var result = evaluator.EvaluateAsync(new JavaScriptScriptEvaluationRequest(
            "return acme.twice(21);", JsonSerializer.SerializeToElement(new { }), CancellationToken.None)).AsTask().GetAwaiter().GetResult();

        Assert.Equal(42, result.Value!.Value.GetInt32());
    }

    // ---- the record (US4, FR-015, FR-016) ----

    [Fact]
    public async Task A_step_that_uses_a_library_records_its_namespace_and_hash_once()
    {
        var (_, _, warnings) = await BothAsync("acme.twice(1) + acme.twice(2)", Text("function twice(n) { return n * 2; }"));

        Assert.Equal(2, warnings.Count); // one from the binding, one from the script
        foreach (var record in warnings)
        {
            Assert.Equal(JavaScriptValueDiagnostics.LibraryUsed, record.Code);
            Assert.Equal(ExecutionWarningSeverity.Information, record.Severity);
            Assert.Equal("acme", record.Details!["namespace"]);
            Assert.Equal(Sha256("function twice(n) { return n * 2; }"), record.Details["hash"]);
            Assert.DoesNotContain("return n * 2", record.Message, StringComparison.Ordinal);
            // A step that read a protected value keeps the record whole: it names no value.
            Assert.Equal(record.Details, record.ProtectedForm!.Details);
            Assert.Equal(record.Message, record.ProtectedForm.Message);
        }
    }

    [Fact]
    public async Task An_evaluation_that_fails_after_using_a_library_has_already_reported_it()
    {
        await using var provider = Build([Text("function fail() { throw new Error('acme said no'); }")]);
        Initialize(provider);
        await using var scope = provider.CreateAsyncScope();
        var binding = new RecordingWarningSink();
        var script = new RecordingWarningSink();

        await Assert.ThrowsAnyAsync<Exception>(async () => await EvaluateBindingAsync(scope, "acme.fail()", binding));
        await Assert.ThrowsAnyAsync<Exception>(async () => await scope.ServiceProvider.GetRequiredService<IJavaScriptScriptEvaluator>()
            .EvaluateAsync(new JavaScriptScriptEvaluationRequest("acme.fail();", JsonSerializer.SerializeToElement(new { }), CancellationToken.None)
            {
                Warnings = script
            }));

        Assert.Equal(JavaScriptValueDiagnostics.LibraryUsed, Assert.Single(binding.Warnings).Code);
        Assert.Equal(JavaScriptValueDiagnostics.LibraryUsed, Assert.Single(script.Warnings).Code);
    }

    [Fact]
    public void The_start_logs_each_library_without_its_text()
    {
        var logs = new List<string>();
        using var provider = Build(
            [Text("function twice(n) { return n * 2; }")],
            services => services.AddSingleton<ILoggerFactory>(new CapturingLoggerFactory(logs)).AddSingleton(typeof(ILogger<>), typeof(Logger<>)));

        Initialize(provider);

        var line = Assert.Single(logs, log => log.Contains("JavaScript library", StringComparison.Ordinal));
        Assert.Contains("'acme'", line, StringComparison.Ordinal);
        Assert.Contains("inline, entry 1", line, StringComparison.Ordinal);
        Assert.Contains(Sha256("function twice(n) { return n * 2; }"), line, StringComparison.Ordinal);
        Assert.Contains("twice", line, StringComparison.Ordinal);
        Assert.DoesNotContain("return n * 2", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_step_that_does_not_use_the_library_records_nothing()
    {
        var (_, _, warnings) = await BothAsync(
            "1 + 1",
            [Text("function twice(n) { return n * 2; }"), Text("function other() { return 1; }", "util")]);

        Assert.Empty(warnings);
    }

    [Fact]
    public async Task Only_the_library_that_was_used_is_recorded()
    {
        var (_, _, warnings) = await BothAsync(
            "util.other()",
            [Text("function twice(n) { return n * 2; }"), Text("function other() { return 1; }", "util")]);

        Assert.All(warnings, record => Assert.Equal("util", record.Details!["namespace"]));
        Assert.Equal(2, warnings.Count);
    }

    [Fact]
    public async Task A_changed_library_has_another_hash()
    {
        var (_, _, before) = await BothAsync("acme.twice(1)", Text("function twice(n) { return n * 2; }"));
        var (_, _, after) = await BothAsync("acme.twice(1)", Text("function twice(n) { return n + n; }"));

        Assert.NotEqual(before[0].Details!["hash"], after[0].Details!["hash"]);
    }

    // ---- registered like any function (FR-018) ----

    [Fact]
    public void Each_library_function_is_registered_as_a_declaration_under_its_full_name()
    {
        using var provider = Build([Text(AcmeLibrary)]);

        var names = provider.GetServices<JavaScriptHostFunctionDeclaration>().Select(declaration => declaration.Name).ToArray();

        Assert.Contains("acme.validateAcmeOrder", names);
        Assert.Contains("acme.acmeValueAt", names);
    }

    [Fact]
    public void No_library_registers_nothing_and_changes_nothing()
    {
        using var provider = Build([]);

        Assert.Empty(provider.GetRequiredService<JavaScriptLibraries>().All);
        Assert.All(provider.GetServices<JavaScriptHostFunctionDeclaration>(), declaration => Assert.DoesNotContain('.', declaration.Name));
    }

    // ---- startup refusals (US2, FR-012, FR-013) ----

    [Fact]
    public void A_library_function_with_a_registered_functions_name_fails_the_start_naming_both()
    {
        using var provider = Build(
            [Text("function lookup(key) { return key; }")],
            services => services.AddSingleton(new JavaScriptHostFunctionDeclaration("acme.lookup", call => call.Arguments[0])));

        var exception = Assert.Throws<InvalidOperationException>(() => Initialize(provider));

        Assert.Contains("JavaScript library 'acme' (inline, entry 1)", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'acme.lookup'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("registered host function", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_libraries_that_declare_one_full_name_fail_the_start()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Build(
            [Text("function twice(n) { return n * 2; }"), Text("function twice(n) { return n + n; }")]));

        Assert.Contains("'acme.twice'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("also declares", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void One_library_that_declares_a_function_twice_fails_the_start()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Build(
            [Text("function twice(n) { return n * 2; }\nfunction twice(n) { return n + n; }")]));

        Assert.Contains("'twice' more than once (line 2)", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "has no namespace")]
    [InlineData("  ", "has no namespace")]
    [InlineData("acme-orders", "not a JavaScript identifier")]
    [InlineData("acme.orders", "not a JavaScript identifier")]
    [InlineData("variables", "reserved name 'variables'")]
    [InlineData("Math", "reserved name 'Math'")]
    [InlineData("newGuid", "reserved name 'newGuid'")]
    [InlineData("setVariable", "reserved name 'setVariable'")]
    public void A_missing_malformed_or_reserved_namespace_fails_the_start(string? @namespace, string expected)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Build(
            [new JavaScriptLibraryOptions { Namespace = @namespace, Text = "function f() { }" }]));

        Assert.Contains("JavaScript library entry 1", exception.Message, StringComparison.Ordinal);
        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_entry_with_no_source_or_two_fails_the_start()
    {
        var none = Assert.Throws<InvalidOperationException>(() => Build([new JavaScriptLibraryOptions { Namespace = "acme" }]));
        var both = Assert.Throws<InvalidOperationException>(() => Build(
            [new JavaScriptLibraryOptions { Namespace = "acme", Path = "acme.js", Text = "function f() { }" }]));

        Assert.Contains("JavaScript library 'acme' has no source", none.Message, StringComparison.Ordinal);
        Assert.Contains("JavaScript library 'acme' has both a path and a text", both.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_file_fails_the_start_naming_the_path()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Build(
            [new JavaScriptLibraryOptions { Namespace = "acme", Path = "no-such-acme-library.js" }]));

        Assert.Contains("JavaScript library 'acme' (no-such-acme-library.js) was not found", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_syntax_error_fails_the_start_with_its_position_and_not_the_text()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Build([Text("function ok() { }\nfunction broken( { acmeSecret }")]));

        Assert.Contains("JavaScript library 'acme' (inline, entry 1) does not parse", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith("syntax error on line 2, column 32.", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("acmeSecret", exception.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("#!/usr/bin/env node\nfunction ok() { }")]
    [InlineData("--> a comment only at the start of a file\nfunction ok() { }")]
    public void A_text_that_is_valid_only_as_a_whole_file_fails_the_start_naming_the_library(string text)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Build([Text(text)]));

        Assert.Contains("JavaScript library 'acme' (inline, entry 1) cannot be used as a library", exception.Message, StringComparison.Ordinal);
        Assert.Contains("valid only as a whole script file", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_function_name_outside_the_naming_rule_fails_the_start_naming_the_library()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Build([Text("function ok() { }\nfunction \u0928\u092e\u0938\u094d\u0924\u0947() { }")]));

        Assert.Contains("JavaScript library 'acme' (inline, entry 1) declares a function on line 2 whose name cannot be used", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_inline_libraries_of_one_namespace_are_told_apart_in_the_message()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Build(
            [Text("function twice(n) { return n * 2; }"), Text("function twice(n) { return n + n; }")]));

        Assert.Contains("(inline, entry 1)", exception.Message, StringComparison.Ordinal);
        Assert.Contains("(inline, entry 2)", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("function ok() { }\nregisterAcme();", "an expression statement", 2)]
    [InlineData("var acmeCount = 0;\nfunction ok() { }", "a variable declaration", 1)]
    [InlineData("function ok() { }\n\nconst acmeRate = 21;", "a variable declaration", 3)]
    [InlineData("class AcmeOrder { }", "a class declaration", 1)]
    [InlineData("if (true) { }", "an if statement", 1)]
    public void A_top_level_statement_that_is_not_a_function_fails_the_start_with_its_kind_and_line_not_its_text(
        string text, string kind, int line)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Build([Text(text)]));

        Assert.Contains($"has {kind} at its top level (line {line})", exception.Message, StringComparison.Ordinal);
        Assert.Contains("function declarations only", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("acmeCount", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("registerAcme", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("acmeRate", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_directive_and_stray_semicolons_at_the_top_level_are_allowed()
    {
        var (binding, _, _) = await BothAsync("acme.twice(2)", Text("\"use strict\";\nfunction twice(n) { return n * 2; };\n;"));

        Assert.Equal(4, binding.GetInt32());
    }

    [Theory]
    [InlineData("function total() { return variables.Order.total; }", "variables")]
    [InlineData("function total() { return input.total; }", "input")]
    [InlineData("function total() { return activities.Read.Result; }", "activities")]
    [InlineData("function total() { return workflow.instanceId; }", "workflow")]
    [InlineData("function total() { return args.total; }", "args")]
    [InlineData("function total() { workflowState.name = 'x'; }", "workflowState")]
    [InlineData("function total() { return complete('Done'); }", "complete")]
    [InlineData("function total() { return getVariable('Total'); }", "getVariable")]
    [InlineData("function total(v) { setVariable('Total', v); }", "setVariable")]
    [InlineData("function total() { return Function('return variables.Total')(); }", "Function")]
    [InlineData("function total(o) { if (o.x) { let variables = 1; } return variables.Total; }", "variables")]
    [InlineData("function total(o) { try { } catch (input) { } return input.total; }", "input")]
    [InlineData("function total(o) { for (const args of o) { } return args.total; }", "args")]
    [InlineData("function total(o) { { function workflow() { } } return workflow.instanceId; }", "workflow")]
    [InlineData("function total(o) { switch (o) { case 1: let activities = 1; } return activities.Read; }", "activities")]
    [InlineData("function total(o) { class A { static { var input = 1; } } return input.total; }", "input")]
    [InlineData("function total() { return globalThis['variables']; }", "globalThis")]
    [InlineData("function total() { return eval('variables'); }", "eval")]
    [InlineData("function total() { return [1].map(function (n) { return n + variables.Total; }); }", "variables")]
    [InlineData("function total(order = variables.Order) { return order; }", "variables")]
    public void A_library_that_reads_workflow_state_itself_fails_the_start(string text, string name)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Build([Text("function first() { }\n" + text)]));

        Assert.Contains($"names '{name}' on line 2", exception.Message, StringComparison.Ordinal);
        Assert.Contains("pass the value as an argument", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("function total(input) { return input.total; }")]
    [InlineData("function total(order) { var variables = order.lines; return variables.length; }")]
    [InlineData("function total(order) { return order.variables.input; }")]
    [InlineData("function total(order) { return { input: order.args, workflow: 1 }; }")]
    [InlineData("function total({ input, args = 2 }) { return input + args; }")]
    [InlineData("function total(order) { try { return order.x; } catch (workflow) { return workflow.message; } }")]
    [InlineData("function total(order) { function complete() { return 1; } return complete(); }")]
    [InlineData("function total(order) { if (order) { var input = order; } return input.total; }")]
    [InlineData("function total(order) { for (const args of order.lines) { if (args.x) return args.x; } return 0; }")]
    [InlineData("function total(order) { { let workflow = order; return [1].map(() => workflow.id); } }")]
    [InlineData("function total(order) { const input = order; return (function inner() { return input.total; })(); }")]
    [InlineData("function total(order) { class Order { input = order; static workflow = 1; args() { return 1; } } return new Order(); }")]
    [InlineData("function total(order) { class variables { static of(o) { return new variables(); } } return variables.of(order); }")]
    [InlineData("function complete(order) { return order; } function total(order) { return complete(order); }")]
    public void A_name_the_library_declares_itself_is_its_own(string text)
    {
        var libraries = JavaScriptLibraries.Load([Text(text)]);

        Assert.Contains("total", Assert.Single(libraries.All).Functions);
    }

    [Theory]
    [InlineData("function total(order) {\n  sum = 0;\n  return sum;\n}", "sum", 2)]
    [InlineData("function total(order) {\n  for (i = 0; i < 2; i++) { }\n}", "i", 2)]
    [InlineData("function total(order) {\n\n  counter++;\n}", "counter", 3)]
    [InlineData("function total(order) {\n  for (key in order) { }\n}", "key", 2)]
    [InlineData("function total(order) {\n  [first, second] = order;\n}", "first", 2)]
    [InlineData("function total(order) {\n  ({ id, ...rest } = order);\n}", "id", 2)]
    [InlineData("function total(order) {\n  for ([key, value] of order) { }\n}", "key", 2)]
    [InlineData("function total(order) {\n  { let sum = 0; }\n  sum = 1;\n}", "sum", 3)]
    public void A_write_to_a_name_nothing_declares_fails_the_start(string text, string name, int line)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Build([Text(text)]));

        Assert.Contains($"assigns to '{name}' on line {line}", exception.Message, StringComparison.Ordinal);
        Assert.Contains("strict mode", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_write_to_a_declared_name_or_to_a_member_is_allowed()
    {
        var libraries = JavaScriptLibraries.Load([Text(
            "function total(order) { var sum = 0; let i, a, b; for (i = 0; i < 2; i++) { sum += i; } [a, b] = order.pair; for (let k in order) { k = k + a + b; } order.total = sum; total.last = sum; return sum; }")]);

        Assert.Single(libraries.All);
    }

    [Fact]
    public void A_library_that_calls_a_host_function_that_reads_variables_fails_the_start()
    {
        using var provider = Build(
            [Text("function first() { }\nfunction total() { return acme.readOrder().total; }")],
            services => services.AddSingleton(new JavaScriptHostFunctionDeclaration(
                "acme.readOrder", call => call.Variables!.Read("order").Value, ReadsVariables: true)));

        var exception = Assert.Throws<InvalidOperationException>(() => Initialize(provider));

        Assert.Contains("calls 'acme.readOrder' on line 2", exception.Message, StringComparison.Ordinal);
        Assert.Contains("pass the value as an argument", exception.Message, StringComparison.Ordinal);
    }

    // ---- helpers ----

    private sealed class CapturingLoggerFactory(List<string> logs) : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(logs);
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }
    }

    private sealed class CapturingLogger(List<string> logs) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            logs.Add(formatter(state, exception));
    }

    private static JavaScriptLibraryOptions Text(string text, string @namespace = "acme") => new() { Namespace = @namespace, Text = text };

    private static string Sha256(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    private static void Initialize(ServiceProvider provider)
    {
        foreach (var initializer in provider.GetServices<IShellInitializer>())
            initializer.InitializeAsync().GetAwaiter().GetResult();
    }

    private static Task<(JsonElement Binding, JsonElement Script, IReadOnlyList<ExecutionWarning> Records)> BothAsync(
        string expression, JavaScriptLibraryOptions library, Action<IServiceCollection>? configure = null) =>
        BothAsync(expression, [library], configure);

    private static async Task<(JsonElement Binding, JsonElement Script, IReadOnlyList<ExecutionWarning> Records)> BothAsync(
        string expression, JavaScriptLibraryOptions[] libraries, Action<IServiceCollection>? configure = null)
    {
        await using var provider = Build(libraries, configure);
        Initialize(provider);
        await using var scope = provider.CreateAsyncScope();
        var sink = new RecordingWarningSink();
        var binding = await EvaluateBindingAsync(scope, expression, sink);
        var script = (await scope.ServiceProvider.GetRequiredService<IJavaScriptScriptEvaluator>()
            .EvaluateAsync(new JavaScriptScriptEvaluationRequest($"return {expression};", JsonSerializer.SerializeToElement(new { }), CancellationToken.None)
            {
                Warnings = sink
            })).Value!.Value;
        return (binding, script, sink.Warnings.Where(warning => warning.Code == JavaScriptValueDiagnostics.LibraryUsed).ToArray());
    }

    private static async Task<JsonElement> EvaluateBindingAsync(IServiceScope scope, string expression, RecordingWarningSink? sink = null)
    {
        var definition = new ExpressionDefinition(
            "JavaScript",
            expression,
            new TypeReference("Any"),
            new Dictionary<string, ExpressionParameterBinding>(),
            JsonSerializer.SerializeToElement(new { }),
            ExpressionCapabilityProfiles.BindingReadonlyV1);
        return await scope.ServiceProvider.GetRequiredService<IPortableJavaScriptEvaluator>()
            .EvaluateAsync(new ExpressionEvaluationRequest(definition, new Dictionary<string, JsonElement>(), CancellationToken.None) { Warnings = sink });
    }

    private static ServiceProvider Build(
        JavaScriptLibraryOptions[] libraries, Action<IServiceCollection>? configure = null, Action<JintFeature>? configureFeature = null)
    {
        var services = new ServiceCollection();
        configure?.Invoke(services);
        var feature = new JintFeature { Libraries = libraries };
        configureFeature?.Invoke(feature);
        feature.ConfigureServices(services);
        return services.BuildServiceProvider();
    }
}
