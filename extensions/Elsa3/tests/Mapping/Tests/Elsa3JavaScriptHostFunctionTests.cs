using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Spec 247: Elsa 3 host functions that Elsa 4 runs the same convert; the rest are refused with guidance naming the
/// Elsa 3 rewrite. Converted sources are run in the Elsa 4 evaluator.
/// </summary>
public sealed class Elsa3JavaScriptHostFunctionTests
{
    [Theory]
    [InlineData("getCorrelationId()", "workflowCorrelationId", WorkflowInstanceExpressionParameterBinding.Members.CorrelationId)]
    [InlineData("getWorkflowInstanceId()", "workflowInstanceId", WorkflowInstanceExpressionParameterBinding.Members.InstanceId)]
    public async Task Instance_metadata_reads_become_a_workflow_instance_parameter(string expression, string parameter, string member)
    {
        var result = await ConvertTextAsync(expression);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var converted = ReadExpression(result);
        Assert.Equal($"args.{parameter}", converted.Source);
        Assert.Equal(member, Assert.IsType<WorkflowInstanceExpressionParameterBinding>(converted.Parameters[parameter]).Member);
    }

    [Fact]
    public async Task A_converted_correlation_id_read_returns_the_instance_value()
    {
        var result = await ConvertTextAsync("return { correlationId: getCorrelationId(), again: getCorrelationId() }");

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var value = await PortableJavaScript.EvaluateAsync(ReadExpression(result), new Dictionary<string, JsonElement>
        {
            ["workflowCorrelationId"] = JsonSerializer.SerializeToElement("c-1"),
        });
        Assert.Equal("c-1", value.GetProperty("correlationId").GetString());
        Assert.Equal("c-1", value.GetProperty("again").GetString());
    }

    [Theory]
    [InlineData("CorrelationId")]
    [InlineData("WorkflowInstanceId")]
    public async Task A_variable_whose_accessor_has_a_built_in_name_is_ambiguous(string variable)
    {
        var result = await ConvertTextAsync($"get{variable}()", new Elsa3Variable { Id = "v", Name = variable, TypeName = "String" });

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
    }

    /// <summary>
    /// A variable named like the parameter a built-in becomes no longer collides with it: the variable is read through the
    /// variables root, the built-in through args (spec 1222 FR-003, FR-026).
    /// </summary>
    [Fact]
    public async Task A_variable_named_like_a_built_in_parameter_is_read_through_its_own_root()
    {
        var result = await ConvertTextAsync("getVariable('workflowCorrelationId') + getCorrelationId()", new Elsa3Variable { Id = "v", Name = "workflowCorrelationId", TypeName = "String" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var expression = ReadExpression(result);
        Assert.Equal("variables.workflowCorrelationId + args.workflowCorrelationId", expression.Source);
        Assert.IsType<VariableExpressionParameterBinding>(expression.Parameters["variables.workflowCorrelationId"]);
        Assert.IsType<WorkflowInstanceExpressionParameterBinding>(expression.Parameters["workflowCorrelationId"]);
    }

    /// <summary>A variable whose generated accessor has a built-in's name leaves the call ambiguous, so it is refused.</summary>
    [Fact]
    public async Task A_variable_whose_accessor_is_a_built_in_is_refused()
    {
        var result = await ConvertTextAsync("getVariable('workflowInstanceId') + getWorkflowInstanceId()", new Elsa3Variable { Id = "v", Name = "workflowInstanceId", TypeName = "String" });

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
    }

    [Fact]
    public async Task A_built_in_called_with_arguments_is_refused()
    {
        var result = await ConvertTextAsync("getCorrelationId('x')");

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability);
    }

    [Fact]
    public async Task A_function_the_script_declares_with_a_built_in_name_is_a_local_call()
    {
        var result = await ConvertTextAsync("(() => { function getCorrelationId() { return 'local'; } return getCorrelationId(); })()");

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Empty(ReadExpression(result).Parameters);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a")]
    [InlineData(" a ")]
    [InlineData("\t\r\n")]
    [InlineData("\u0085")]
    [InlineData("  　")]
    [InlineData("﻿")]
    [InlineData("\u001C")]
    public async Task String_helpers_return_what_dotnet_returned(string? value)
    {
        var result = await ConvertTextAsync(
            "return { empty: isNullOrEmpty(getVariable('s')), blank: isNullOrWhiteSpace(getVariable('s')) }",
            new Elsa3Variable { Id = "s", Name = "s", TypeName = "String" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var evaluated = await PortableJavaScript.EvaluateAsync(ReadExpression(result), new Dictionary<string, JsonElement>
        {
            ["s"] = JsonSerializer.SerializeToElement(value),
        });
        Assert.Equal(string.IsNullOrEmpty(value), evaluated.GetProperty("empty").GetBoolean());
        Assert.Equal(string.IsNullOrWhiteSpace(value), evaluated.GetProperty("blank").GetBoolean());
    }

    [Fact]
    public async Task A_string_helper_in_a_single_expression_is_wrapped_with_its_prelude()
    {
        var result = await ConvertTextAsync("isNullOrEmpty('') && isNullOrEmpty('')");

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var source = ReadExpression(result).Source;
        Assert.StartsWith("(function () {\nfunction __isNullOrEmpty(v)", source, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(source, "function __isNullOrEmpty"));
        Assert.True((await PortableJavaScript.EvaluateAsync(ReadExpression(result))).GetBoolean());
    }

    [Fact]
    public async Task A_string_helper_evaluates_its_argument_once()
    {
        var result = await ConvertTextAsync("var calls = []; isNullOrWhiteSpace((calls.push(1), ' ')); calls.length");

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(1, (await PortableJavaScript.EvaluateAsync(ReadExpression(result))).GetInt32());
    }

    [Fact]
    public async Task A_string_helper_in_a_script_gets_its_prelude()
    {
        var root = Sequence("root", Activity("node", "Elsa.RunJavaScript", ("script", Literal("isNullOrEmpty('')"))));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(
            "function __isNullOrEmpty(v) { return v == null || v === \"\"; }\nreturn __isNullOrEmpty('')",
            Text(Input(Node(result.Value!.State, "node"), "script")));
    }

    [Theory]
    [InlineData("isNullOrEmpty()")]
    [InlineData("isNullOrEmpty('a', 'b')")]
    public async Task A_string_helper_with_other_than_one_argument_is_refused(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability);
    }

    [Fact]
    public async Task A_script_declaring_the_prelude_name_is_ambiguous()
    {
        var result = await ConvertTextAsync("var __isNullOrEmpty = 1; isNullOrEmpty('')");

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
    }

    [Theory]
    [InlineData("DateTime.Now", "DateTime", "Date or Temporal")]
    [InlineData("Guid.Empty", "Guid", "parseGuid(text)")]
    [InlineData("crypto.randomUUID()", "crypto.randomUUID", "newGuid()")]
    [InlineData("setCorrelationId('x')", "setCorrelationId", "Correlate activity")]
    [InlineData("setWorkflowInstanceName('x')", "setWorkflowInstanceName", "Set Name activity")]
    public async Task A_refused_construct_names_itself_and_the_elsa3_rewrite(string expression, string named, string guidance)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability);
        Assert.Contains($"'{named}'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(guidance, diagnostic.Guidance, StringComparison.Ordinal);
    }

    /// <summary>
    /// A refused Elsa 3 built-in a host function may take over is a missing host function (spec 1237 FR-016a): it names
    /// itself, the Elsa 3 rewrite and the naming route, and carries the function name as ComponentName.
    /// </summary>
    [Theory]
    [InlineData("streamToBase64('x')", "streamToBase64", "activity")]
    [InlineData("streamToBytes(null)", "streamToBytes", "activity")]
    [InlineData("getConfig('Key')", "getConfig", "workflow input")]
    [InlineData("getWorkflowDefinitionId()", "getWorkflowDefinitionId", "correlation ID and the instance ID")]
    [InlineData("getLastResult()", "getLastResult", "variable")]
    public async Task A_refused_builtin_a_host_function_may_take_over_is_a_missing_host_function(string expression, string named, string guidance)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(named, diagnostic.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.Contains($"'{named}'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(guidance, diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Contains($"'acme.{named}'", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, other => other.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability);
    }

    // Spec 1208 FR-027: a RunJavaScript script's setOutcome / setOutcomes converts to the returned completion form.
    [Theory]
    [InlineData("setOutcome('Approved')")]
    [InlineData("setOutcomes(['Approved', 'Logged'])")]
    public async Task A_script_setting_a_literal_outcome_converts_to_the_returned_completion_form(string script)
    {
        var root = Sequence("root",
            Activity("before", "Elsa.WriteLine", ("text", Literal("a"))),
            Activity("node", "Elsa.RunJavaScript", ("script", Literal(script))));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability);
        var converted = Text(Input(Node(result.Value!.State, "node"), "script"));
        Assert.Contains("complete(", converted, StringComparison.Ordinal);
        Assert.DoesNotContain("setOutcome(", converted, StringComparison.Ordinal);
        Assert.DoesNotContain("setOutcomes(", converted, StringComparison.Ordinal);
    }

    // Review round 1: a returned comma expression stays one argument of complete(...), whose value is its last
    // operand as Elsa 3 returned it, not two arguments that would shift the selection.
    [Theory]
    [InlineData("setOutcome('Approved'); return 1, 2;", "complete((1, 2), ")]
    [InlineData("setOutcome('Approved'); 1, 2", "complete((1, 2), ")]
    public async Task A_returned_comma_expression_stays_one_completion_result(string script, string expected)
    {
        var root = Sequence("root",
            Activity("before", "Elsa.WriteLine", ("text", Literal("a"))),
            Activity("node", "Elsa.RunJavaScript", ("script", Literal(script))));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains(expected, Text(Input(Node(result.Value!.State, "node"), "script")), StringComparison.Ordinal);
    }

    // Review round 1: Elsa 4 reserves 'complete' in a script activity whether or not the script sets an outcome, so a
    // script that declares it is refused at import (with the rename) rather than importing and failing draft validation.
    [Theory]
    [InlineData("function complete(x) { return x; } return complete(1);")]
    [InlineData("var complete = 1; return complete;")]
    [InlineData("function complete(x) { return x; } setOutcome('Approved'); return complete(1);")]
    public async Task A_script_declaring_complete_is_refused_with_rename_guidance(string script)
    {
        var root = Sequence("root",
            Activity("before", "Elsa.WriteLine", ("text", Literal("a"))),
            Activity("node", "Elsa.RunJavaScript", ("script", Literal(script))));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root));

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability);
        Assert.Contains("'complete'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("another name", diagnostic.Guidance, StringComparison.Ordinal);
    }

    // Review round 2: 'complete' is reserved in every JavaScript surface, so an input expression that declares it is
    // refused at import too, rather than importing and failing draft validation (JavaScript/ReservedName).
    [Theory]
    [InlineData("(function () { var complete = 'x'; return complete; })()")]
    [InlineData("((complete) => complete)('x')")]
    public async Task An_expression_declaring_complete_is_refused_with_rename_guidance(string expression)
    {
        var root = Sequence("root", Activity("node", "Elsa.WriteHttpResponse", ("content", Expression("JavaScript", expression, "Object"))));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root));

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability);
        Assert.Contains("'complete'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("another name", diagnostic.Guidance, StringComparison.Ordinal);
    }

    /// <summary>
    /// Spec 1208 FR-027: a computed name declares the catch-all on the possible outcomes whichever order the members
    /// have, and the possible outcomes are published as a JSON list, not as text Elsa 4 would split at its commas.
    /// </summary>
    [Fact]
    public async Task A_computed_outcome_declares_the_catch_all_on_the_possible_outcomes_list()
    {
        var root = Sequence("root",
            Activity("node", "Elsa.RunJavaScript",
                ("script", Literal("setOutcome(variables.decision)")),
                ("possibleOutcomes", Literal("[\"Approved\",\"Rejected\"]", "List<String>"))));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root,
            variables: [new Elsa3Variable { Id = "decision", Name = "decision", TypeName = "String" }]));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var possibleOutcomes = Input(Node(result.Value!.State, "node"), "possibleOutcomes");
        var list = Assert.IsType<JsonElement>(possibleOutcomes.Value.Value);
        Assert.Equal(["Approved", "Rejected", "Unlisted outcome"], list.EnumerateArray().Select(item => item.GetString()));
    }

    // Spec 1208 FR-027, Q7: a computed name is refused when the activity lists no possible outcomes.
    [Theory]
    [InlineData("var name = 'Appro' + 'ved'; setOutcome(name)")]
    [InlineData("var names = ['Approved']; setOutcomes(names)")]
    public async Task A_script_setting_a_computed_outcome_without_possible_outcomes_refuses_the_whole_definition(string script)
    {
        var root = Sequence("root",
            Activity("before", "Elsa.WriteLine", ("text", Literal("a"))),
            Activity("node", "Elsa.RunJavaScript", ("script", Literal(script))));

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root));

        Assert.False(result.Succeeded);
        Assert.Null(result.Value);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability);
        Assert.Contains("computed name", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("Possible Outcomes", diagnostic.Guidance, StringComparison.Ordinal);
    }

    // Spec 1208 FR-027: outside a RunJavaScript script (an input expression) setOutcome stays refused.
    [Theory]
    [InlineData("setOutcome('Approved')", "setOutcome")]
    [InlineData("setOutcomes(['Approved', 'Logged'])", "setOutcomes")]
    public async Task An_input_expression_setting_an_outcome_is_refused(string expression, string named)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability);
        Assert.Contains($"'{named}'", diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// An unmatched function is a missing host function (ELS3-JS-HOST-FUNCTION-MISSING, spec 1237 FR-016a), with guidance to
    /// register it under a namespace prefix (#5664) and its name as ComponentName, whether the call reaches the generic
    /// refusal (it has arguments) or the generated-accessor lookup (a get… call without arguments, such as
    /// getCustomerData()).
    /// </summary>
    [Theory]
    [InlineData("getConfiguration('Key')", "getConfiguration")]
    [InlineData("getCustomer()", "getCustomer")]
    [InlineData("getCustomerData()", "getCustomerData")]
    [InlineData("lookupCustomer('c-1')", "lookupCustomer")]
    // #6215: an Elsa 4 built-in that Elsa 3 did not have is, in an Elsa 3 script, the host's own global.
    [InlineData("deepClone({ a: 1 })", "deepClone")]
    public async Task An_unmatched_host_function_is_a_missing_host_function_with_the_naming_route(string expression, string name)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(name, diagnostic.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.DoesNotContain(result.Diagnostics, other => other.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability);
        Assert.Contains($"JavaScript calls '{name}', which an Elsa 4 script cannot call", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains($"'acme.{name}'", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Contains($"'<prefix>.{name}'", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.DoesNotContain("deterministic", diagnostic.Guidance, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("(() => { x = 1; return x; })()")]
    [InlineData("(() => { for (x of [1]) {} return x; })()")]
    [InlineData("(() => { with ({ a: 1 }) { return a + DateTime.Now; } })()")]
    public async Task Names_the_script_creates_or_scopes_itself_are_no_missing_host_functions(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
    }

    [Theory]
    [InlineData("typeof foo === 'undefined' ? 1 : 2")]
    [InlineData("typeof foo")]
    public async Task A_typeof_operand_is_feature_detection_not_a_read(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    [Fact]
    public async Task A_typeof_guarded_read_still_reports_the_read()
    {
        var result = await ConvertTextAsync("typeof foo === 'undefined' ? 1 : foo");

        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("foo", diagnostic.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
    }

    /// <summary>
    /// A name the script writes itself before every use is an implicit global it creates, not a missing host function, for
    /// calls too. A use before the write is a component (see A_name_read_before_the_scripts_own_write_stays_a_component).
    /// </summary>
    [Theory]
    [InlineData("(() => { helper = function () { return 1; }; return helper(); })()")]
    [InlineData("(() => { getConfig = () => 1; return getConfig(); })()")]
    [InlineData("(() => { for (item of [1]) {} return item.a + item; })()")]
    public async Task A_called_name_the_script_writes_itself_is_no_missing_host_function(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.UnsupportedShape &&
                                                          diagnostic.Message.Contains("never declares", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
    }

    /// <summary>Under a with statement no name is known to be a custom global, and the with statement itself is the refusal.</summary>
    [Theory]
    [InlineData("(() => { with ({ fmt: (v) => v }) { return fmt(1); } })()")]
    [InlineData("(() => { with ({ fmt: 1 }) { return fmt; } })()")]
    [InlineData("(() => { with ({ a: 1 }) { return lookupCustomer(a) + DateTime.Now; } })()")]
    public async Task A_with_statement_is_refused_and_reports_no_missing_host_function(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.UnsupportedShape &&
                                                          diagnostic.Message.Contains("with statement", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
    }

    /// <summary>Elsa 3's CLR namespaces and importNamespace are .NET usage, never a component to build.</summary>
    [Theory]
    [InlineData("System.Environment.MachineName")]
    [InlineData("new System.Text.StringBuilder().ToString()")]
    [InlineData("Microsoft.VisualBasic.Strings.Left('abc', 1)")]
    [InlineData("(() => { const io = importNamespace('System.IO'); return io.Path.GetTempPath(); })()")]
    [InlineData("(() => { const sys = System; return sys.Environment.MachineName; })()")]
    public async Task A_dotnet_namespace_is_dotnet_usage_not_a_missing_host_function(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
        Assert.DoesNotContain(expression, refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Environment", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
    }

    [Fact]
    public async Task A_script_declaring_its_own_System_is_no_dotnet_usage()
    {
        var result = await ConvertTextAsync("(() => { const System = { name: 'local' }; return System.name; })()");

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    /// <summary>A refusal on another ground still lists the custom globals the script reads, so the report names every component.</summary>
    [Theory]
    [InlineData("(() => { const f = lookupCustomer; var complete = 1; return f; })()", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("(() => { const n = 010; return lookupCustomer; })()", Elsa3ImportDiagnosticCodes.UnsupportedShape)]
    [InlineData("const f = lookupCustomer; if (f) { 1 }", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    [InlineData("(() => { const n = 010; return lookupCustomer(n); })()", Elsa3ImportDiagnosticCodes.UnsupportedShape)]
    public async Task A_read_custom_global_is_reported_next_to_any_other_refusal(string expression, string otherCode)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == otherCode);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("lookupCustomer", missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
    }

    /// <summary>
    /// Annex B: Elsa 3's sloppy mode made a block's function declaration visible in the whole function; Elsa 4's strict mode
    /// scopes it to the block. A use outside the block is refused with the move, never as a component.
    /// </summary>
    [Theory]
    [InlineData("if (true) { function helper() { return 1; } } return helper();")]
    [InlineData("if (true) { function helper() { return 1; } } return [1].map(helper);")]
    [InlineData("(function () { { function helper() { return 1; } } return helper(); })()")]
    public async Task A_block_function_used_outside_its_block_is_refused_with_the_move(string script)
    {
        var expression = script.StartsWith("(function", StringComparison.Ordinal) ? script : $"(() => {{ {script} }})()";

        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.UnsupportedShape);
        Assert.Contains("'helper'", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("top of the script", refusal.Guidance, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
    }

    /// <summary>Declared locals, parameters, catch parameters and functions, including a block function used inside its block, are no custom globals.</summary>
    [Theory]
    [InlineData("(() => { const helper = () => 1; return helper() + helper; })()")]
    [InlineData("((helper) => helper() + 1)(() => 1)")]
    [InlineData("(() => { try { throw () => 1; } catch (helper) { return helper(); } })()")]
    [InlineData("(() => { function helper() { return 1; } return [1].map(helper).length + helper(); })()")]
    [InlineData("(() => { if (true) { function helper() { return 1; } return helper(); } return 0; })()")]
    [InlineData("(() => { var helper; helper = function () { return 1; }; return helper(); })()")]
    public async Task Declared_names_are_no_missing_host_functions(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    // ---- #5664: an Elsa 3 custom function rebuilt as a prefixed Elsa 4 host function ----

    private static readonly JavaScriptHostFunctionDeclaration LookupCustomer =
        new("acme.lookupCustomer", _ => JsonSerializer.SerializeToElement(new { name = "Ada" }));

    [Fact]
    public async Task A_matched_global_is_rewritten_to_its_prefixed_host_function_and_runs()
    {
        var result = await ConvertTextAsync("lookupCustomer('c-1').name", [LookupCustomer]);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var converted = ReadExpression(result);
        Assert.Equal("acme.lookupCustomer('c-1').name", converted.Source);
        var value = await PortableJavaScript.EvaluateAsync(converted, configure: services => services.AddSingleton(LookupCustomer));
        Assert.Equal("Ada", value.GetString());
    }

    [Fact]
    public async Task An_elsa3_global_named_like_a_newer_elsa4_built_in_is_matched_to_its_host_function()
    {
        // #6215: Elsa 3 had no deepClone, so an Elsa 3 call of it is the host's own global, not the Elsa 4 built-in.
        var copy = new JavaScriptHostFunctionDeclaration("acme.deepClone", call => call.Arguments[0]);

        var result = await ConvertTextAsync("deepClone(getVariable('Key'))", [copy], new Elsa3Variable { Id = "v", Name = "Key", TypeName = "String" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("acme.deepClone(variables.Key)", ReadExpression(result).Source);
    }

    [Fact]
    public async Task A_matched_global_call_converts_its_arguments()
    {
        var lookup = new JavaScriptHostFunctionDeclaration("acme.lookup", call => call.Arguments[0]);

        var result = await ConvertTextAsync("lookup(getVariable('Key'))", [lookup], new Elsa3Variable { Id = "v", Name = "Key", TypeName = "String" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("acme.lookup(variables.Key)", ReadExpression(result).Source);
    }

    /// <summary>
    /// A host function receives its arguments as JSON, so passing a variable to one cannot change it: a reusable workflow's
    /// script that does converts, as with a built-in.
    /// </summary>
    [Fact]
    public async Task A_reusable_script_passing_a_variable_to_a_matched_global_converts()
    {
        var lookup = new JavaScriptHostFunctionDeclaration("acme.lookup", call => call.Arguments[0]);
        var root = Sequence("root", Activity("node", "Elsa.RunJavaScript", ("script", Literal("return lookup(getVariable('Order'));"))));

        var result = await ConversionServices.ConvertAsync(
            RealActivityCatalog.Create(),
            ConversionServices.Definition(root, variables: [new Elsa3Variable { Id = "order-id", Name = "Order", TypeName = "Object" }]),
            isReusable: true,
            configure: services => services.AddSingleton(lookup));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    /// <summary>
    /// A claimed converted name stays native. Since spec 1241 a reusable script writes its own variables, so a write through
    /// it (String runs the argument's toString, which changes the variable) converts exactly as in a workflow.
    /// </summary>
    [Fact]
    public async Task A_reusable_script_writing_through_a_claimed_converted_name_converts_as_in_a_workflow()
    {
        var claim = new JavaScriptHostFunctionDeclaration("acme.String", _ => default);
        var root = Sequence("root", Activity("node", "Elsa.RunJavaScript", ("script",
            Literal("const o = getVariable('Order'); String({ toString() { o.Status = 'Paid'; return ''; } }); return 1;"))));

        async Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(bool isReusable) =>
            await ConversionServices.ConvertAsync(
                RealActivityCatalog.Create(),
                ConversionServices.Definition(root, variables: [new Elsa3Variable { Id = "order-id", Name = "Order", TypeName = "Object" }]),
                isReusable: isReusable,
                configure: services => services.AddSingleton(claim));

        var workflow = await ConvertAsync(false);
        var reusable = await ConvertAsync(true);

        Assert.True(workflow.Succeeded, Describe(workflow.Diagnostics));
        Assert.True(reusable.Succeeded, Describe(reusable.Diagnostics));
        Assert.Equal(Text(Input(Node(workflow.Value!.State, "node"), "script")), Text(Input(Node(reusable.Value!.State, "node"), "script")));
    }

    /// <summary>A host function does not take over a name the converter converts itself.</summary>
    [Fact]
    public async Task A_host_function_named_like_a_converted_name_keeps_the_conversion()
    {
        JavaScriptHostFunctionDeclaration[] claims =
        [
            new("acme.toJson", _ => default),
            new("acme.newGuid", _ => default),
        ];

        var result = await ConvertTextAsync("toJson({ a: 1 }) + newGuid()", claims);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("JSON.stringify({ a: 1 }) + newGuid()", ReadExpression(result).Source);
    }

    /// <summary>
    /// A standard JavaScript global, or an Elsa 3 built-in the converter converts itself, is never matched: a host function
    /// that happens to carry the name neither takes the call nor turns a reference into a replaced-function refusal.
    /// </summary>
    [Theory]
    [InlineData("url.encodeURIComponent", "encodeURIComponent('a b')")]
    [InlineData("acme.isNaN", "isNaN(1)")]
    [InlineData("acme.isNullOrEmpty", "['a', ''].filter(isNullOrEmpty)")]
    [InlineData("acme.getWorkflowInstanceId", "[getWorkflowInstanceId][0]")]
    [InlineData("acme.variables", "Object.keys(variables).length")]
    [InlineData("acme.hasOwnProperty", "hasOwnProperty('x')")]
    [InlineData("acme.__proto__", "__proto__ === Object.prototype")]
    [InlineData("acme.target", "(() => { function F() { return new.target ? 1 : 0; } return F(); })()")]
    public async Task A_host_function_named_like_a_native_or_converted_global_is_not_matched(string hostFunction, string expression)
    {
        var withHostFunction = await ConvertTextAsync(expression, [new JavaScriptHostFunctionDeclaration(hostFunction, _ => default)]);
        var without = await ConvertTextAsync(expression);

        Assert.Equal(without.Succeeded, withHostFunction.Succeeded);
        Assert.Equal(
            without.Diagnostics.Select(diagnostic => diagnostic.Code).Order(StringComparer.Ordinal),
            withHostFunction.Diagnostics.Select(diagnostic => diagnostic.Code).Order(StringComparer.Ordinal));
        if (withHostFunction.Succeeded)
            Assert.Equal(ReadExpression(without).Source, ReadExpression(withHostFunction).Source);
    }

    /// <summary>
    /// A refused Elsa 3 built-in a host function may take over names the registration route; one it may not, such as
    /// the instance-name reader, does not.
    /// </summary>
    [Theory]
    [InlineData("getLastResult()", "getLastResult", true)]
    [InlineData("streamToBytes(x)", "streamToBytes", true)]
    [InlineData("getWorkflowInstanceName()", "getWorkflowInstanceName", false)]
    public async Task A_refused_elsa3_built_in_names_the_registration_route_only_when_it_can_be_matched(string expression, string name, bool matchable)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Message.Contains($"'{name}'", StringComparison.Ordinal));
        Assert.Equal(matchable, diagnostic.Guidance?.Contains($"'<prefix>.{name}'", StringComparison.Ordinal) == true);
    }

    /// <summary>A refused call whose name is also a variable's generated accessor gets no advice to register a host function.</summary>
    [Fact]
    public async Task A_refused_call_that_is_also_a_generated_accessor_gets_no_registration_guidance()
    {
        var result = await ConvertTextAsync("getConfig('Key')", new Elsa3Variable { Id = "v", Name = "Config", TypeName = "String" });

        Assert.False(result.Succeeded);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Guidance?.Contains("register a host function", StringComparison.Ordinal) == true);
    }

    /// <summary>A refused call to a name no host function can take over gets no advice to register one.</summary>
    [Theory]
    [InlineData("encodeURIComponent('a b')")]
    [InlineData("Guid()")]
    public async Task A_refused_unmatchable_global_gets_no_registration_guidance(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Guidance?.Contains("register a host function", StringComparison.Ordinal) == true);
    }

    /// <summary>
    /// An Elsa 3 built-in the converter refuses (spec 247) is matched like a custom function: a host that rebuilt it under a
    /// namespace gets the call rewritten instead of the refusal.
    /// </summary>
    [Fact]
    public async Task A_host_function_named_like_a_refused_elsa3_built_in_takes_the_call()
    {
        var configuration = new JavaScriptHostFunctionDeclaration("acme.getConfig", _ => default);

        var result = await ConvertTextAsync("getConfig('Key')", [configuration]);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("acme.getConfig('Key')", ReadExpression(result).Source);
    }

    /// <summary>A matched Elsa 3 built-in that is also a variable's generated accessor is ambiguous, as a custom function is.</summary>
    [Theory]
    [InlineData("acme.getConfig", "getConfig()", "Config")]
    [InlineData("acme.getLastResult", "getLastResult()", "LastResult")]
    public async Task A_matched_elsa3_built_in_that_is_also_a_generated_accessor_is_ambiguous(string hostFunction, string expression, string variable)
    {
        var result = await ConvertTextAsync(expression, [new JavaScriptHostFunctionDeclaration(hostFunction, _ => default)],
            new Elsa3Variable { Id = "v", Name = variable, TypeName = "String" });

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
    }

    /// <summary>Only the whole name after the prefix matches; a host function with another member name leaves the refusal.</summary>
    [Fact]
    public async Task A_host_function_with_another_member_name_does_not_match()
    {
        var lookup = new JavaScriptHostFunctionDeclaration("acme.lookup", _ => default);

        var result = await ConvertTextAsync("lookupCustomer('c-1')", [lookup]);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing &&
            diagnostic.Message.Contains("'lookupCustomer'", StringComparison.Ordinal));
    }

    /// <summary>
    /// An undeclared global used only as a value, with no host function registered, is a missing host function too
    /// (spec 1237 FR-016a): before, it converted silently and failed at run time. Each name is reported once.
    /// </summary>
    [Theory]
    [InlineData("items.map(lookupCustomer)", "lookupCustomer")]
    [InlineData("(() => { const f = lookupCustomer; return [f, lookupCustomer]; })()", "lookupCustomer")]
    public async Task An_undeclared_global_used_as_a_value_is_a_missing_host_function(string expression, string name)
    {
        var result = await ConvertTextAsync($"(() => {{ const items = []; return {expression}; }})()");

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(name, diagnostic.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.Contains($"'{name}'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains($"'acme.{name}'", diagnostic.Guidance, StringComparison.Ordinal);
    }

    /// <summary>A name no host function can take over (a standard JavaScript global) used as a value is not a component.</summary>
    [Fact]
    public async Task A_standard_global_used_as_a_value_is_not_a_missing_host_function()
    {
        var result = await ConvertTextAsync("[1.5].map(Math.round).concat([undefined, NaN]).length");

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
    }

    [Fact]
    public async Task A_global_two_namespaces_carry_is_ambiguous()
    {
        var other = new JavaScriptHostFunctionDeclaration("other.lookupCustomer", _ => default);

        var result = await ConvertTextAsync("lookupCustomer()", [LookupCustomer, other]);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
        Assert.Contains("'acme.lookupCustomer', 'other.lookupCustomer'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_matched_global_that_is_also_a_generated_accessor_is_ambiguous()
    {
        var getCustomer = new JavaScriptHostFunctionDeclaration("acme.getCustomer", _ => default);

        var result = await ConvertTextAsync("getCustomer()", [getCustomer], new Elsa3Variable { Id = "v", Name = "Customer", TypeName = "String" });

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
    }

    /// <summary>
    /// Elsa 3 generated <c>get{Name}</c> for a workflow input too (verbatim name; in a reusable run the input is declared as a
    /// variable). Converted, the accessor reads the input, so a host function of that member name is ambiguous either way.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_matched_global_that_is_also_an_input_accessor_is_ambiguous(bool isReusable)
    {
        var getCustomInput = new JavaScriptHostFunctionDeclaration("acme.getCustomInput", _ => default);
        var definition = ConversionServices.Definition(
            Sequence("root", Activity("node", "Elsa.RunJavaScript", ("script", Literal("return getCustomInput();")))));
        definition.Inputs = [new Elsa3WorkflowArgumentDefinition { Name = "CustomInput", Type = "Object" }];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), definition, isReusable: isReusable,
            configure: services => services.AddSingleton(getCustomInput));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference &&
            diagnostic.Message.Contains("'getCustomInput'", StringComparison.Ordinal));
    }

    /// <summary>
    /// Elsa 3 generated no setter for a workflow input, so a host function named set{Input} takes the call in a standalone
    /// workflow. In a reusable run Elsa 3 declared the input as a variable with a setter, so the name is ambiguous there.
    /// </summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task A_matched_setter_named_after_an_input_clashes_only_where_elsa3_generated_one(bool isReusable, bool converts)
    {
        var setCustomInput = new JavaScriptHostFunctionDeclaration("acme.setCustomInput", _ => default);
        var definition = ConversionServices.Definition(
            Sequence("root", Activity("node", "Elsa.RunJavaScript", ("script", Literal("return setCustomInput(1);")))));
        definition.Inputs = [new Elsa3WorkflowArgumentDefinition { Name = "CustomInput", Type = "Object" }];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), definition, isReusable: isReusable,
            configure: services => services.AddSingleton(setCustomInput));

        Assert.Equal(converts, result.Succeeded);
        if (converts)
            Assert.Contains("acme.setCustomInput(1)", Text(Input(Node(result.Value!.State, "node"), "script")), StringComparison.Ordinal);
        else
            Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
    }

    /// <summary>Two variables whose generated accessor is the same name: Elsa 3 generated it, so the clash stands.</summary>
    [Fact]
    public async Task A_matched_global_that_is_also_an_ambiguous_generated_accessor_is_ambiguous()
    {
        var getCustomer = new JavaScriptHostFunctionDeclaration("acme.getCustomer", _ => default);

        var result = await ConvertTextAsync("getCustomer()", [getCustomer],
            new Elsa3Variable { Id = "v1", Name = "customer", TypeName = "String" },
            new Elsa3Variable { Id = "v2", Name = "Customer", TypeName = "String" });

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference &&
            diagnostic.Message.StartsWith("JavaScript calls 'getCustomer', which has two meanings", StringComparison.Ordinal));
    }

    // The finding says how to find out which meaning Elsa 3 used, and that the calls are renamed with the variable.
    [Fact]
    public async Task A_name_that_is_a_replaced_function_and_a_variable_accessor_says_how_to_find_the_meaning_and_what_to_rename()
    {
        var getRegion = new JavaScriptHostFunctionDeclaration("acme.getRegion", _ => default);

        var result = await ConvertTextAsync("getRegion()", [getRegion], new Elsa3Variable { Id = "v1", Name = "Region", TypeName = "Object" });

        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
        Assert.Contains("the accessor Elsa 3 generated for the variable, input or activity output named 'Region'", error.Message, StringComparison.Ordinal);
        Assert.Contains("the Elsa 3 host application decided which, not the workflow", error.Message, StringComparison.Ordinal);
        // What decides it is in the host's source, and is the same for every workflow; the test run is the fallback.
        Assert.Contains("Only a function set by a handler registered after Elsa's (after the AddElsa call, or by a feature applied after the JavaScript feature) replaces the accessor", error.Message, StringComparison.Ordinal);
        Assert.StartsWith("Which meaning Elsa 3 used is the same for every workflow of one host, so decide it once: in the Elsa 3 host's source, find where the function 'getRegion' is set", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("Without the host's source, the workflow itself often tells, provided it works in Elsa 3 today", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("When that does not settle it: in Elsa 3, run a workflow in which a Set Variable gives 'Region' a value you will recognise", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("No one change is right in both cases", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("When Elsa 3 used the variable: rename every read and write of it in every script of the workflow with it, 'getRegion()' to 'getRegionValue()'", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("When Elsa 3 used the custom function: leave the 'getRegion()' calls as they are", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("Before: ", error.Guidance, StringComparison.Ordinal);
        Assert.Contains("Check: search the workflow for 'Region' afterwards", error.Guidance, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_script_declaring_the_namespace_root_is_refused()
    {
        var result = await ConvertTextAsync("const acme = 1; return lookupCustomer();", [LookupCustomer]);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
        Assert.Contains("'acme'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_function_the_script_declares_itself_is_not_rewritten()
    {
        var result = await ConvertTextAsync("function lookupCustomer() { return 1; } return lookupCustomer();", [LookupCustomer]);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain("acme", ReadExpression(result).Source, StringComparison.Ordinal);
    }

    // ---- #5691: a replaced global used other than in a direct call ----

    /// <summary>
    /// Only a direct call is rewritten, so an alias, a callback, a stored function, a shorthand property, a typeof test or
    /// a construction is refused once per name, with guidance to call the function directly.
    /// </summary>
    [Theory]
    [InlineData("(() => { const find = lookupCustomer; return find('c-1'); })()")]
    [InlineData("['c-1'].map(lookupCustomer)")]
    [InlineData("(() => { const helpers = {}; helpers.find = lookupCustomer; return helpers.find('c-1'); })()")]
    [InlineData("({ lookupCustomer }).lookupCustomer('c-1')")]
    [InlineData("typeof lookupCustomer")]
    [InlineData("new lookupCustomer('c-1')")]
    [InlineData("lookupCustomer('c-1') && [lookupCustomer, lookupCustomer]")]
    public async Task A_matched_global_used_other_than_in_a_direct_call_is_refused(string expression)
    {
        var result = await ConvertTextAsync(expression, [LookupCustomer]);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ImportDiagnosticCodes.ReplacedFunctionReference, diagnostic.Code);
        Assert.Contains("'lookupCustomer' as a value", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("'acme.lookupCustomer'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("lookupCustomer(item)", diagnostic.Guidance, StringComparison.Ordinal);
    }

    /// <summary>A property name, a member name or a script's own binding is not a reference to the replaced global.</summary>
    [Theory]
    [InlineData("({ lookupCustomer: 1 }).lookupCustomer")]
    [InlineData("(() => { const lookupCustomer = id => id; return ['c-1'].map(lookupCustomer); })()")]
    [InlineData("['c-1'].map(id => lookupCustomer(id).name)")]
    public async Task A_name_that_is_not_a_reference_to_the_matched_global_converts(string expression)
    {
        var result = await ConvertTextAsync(expression, [LookupCustomer]);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    /// <summary>Without a host function of that member name the name is not a replaced global, so no reference diagnostic is reported.</summary>
    [Fact]
    public async Task An_unmatched_global_used_as_a_value_gets_no_replaced_reference_diagnostic()
    {
        var result = await ConvertTextAsync("['c-1'].map(lookupCustomer)");

        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ReplacedFunctionReference);
    }

    /// <summary>A write to the name, directly or through a destructuring target, is an undeclared write, not a reference.</summary>
    [Theory]
    [InlineData("(() => { lookupCustomer = null; return 1; })()")]
    [InlineData("(() => { lookupCustomer++; return 1; })()")]
    [InlineData("(() => { [lookupCustomer] = [1]; return 1; })()")]
    [InlineData("(() => { ({ lookupCustomer } = { lookupCustomer: 1 }); return 1; })()")]
    [InlineData("(() => { ({ a: [lookupCustomer = 2] } = { a: [] }); return 1; })()")]
    [InlineData("(() => { [...lookupCustomer] = [1]; return 1; })()")]
    [InlineData("(() => { for ([lookupCustomer] of [[1]]) {} return 1; })()")]
    public async Task A_write_to_a_matched_global_is_an_undeclared_write(string expression)
    {
        var result = await ConvertTextAsync(expression, [LookupCustomer]);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ImportDiagnosticCodes.UnsupportedShape, diagnostic.Code);
    }

    // ---- Review round 4: what the missing-host-function report lists, and the guidance it gives ----

    /// <summary>
    /// The .NET-usage refusal keeps the other custom globals the script calls (spec 1237 FR-016a), but not a name the
    /// analysis flagged as .NET: the constructed type, or the root of a flagged member call.
    /// </summary>
    [Theory]
    [InlineData("lookupCustomer(new Uri('http://a').Host)", "Uri")]
    [InlineData("lookupCustomer(Uri.EscapeDataString('a'))", "Uri")]
    [InlineData("lookupCustomer(1) + myLib.Format(1)", "myLib")]
    public async Task The_dotnet_usage_refusal_keeps_the_custom_globals_but_not_the_dotnet_names(string expression, string dotNetName)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("lookupCustomer", missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Metadata.TryGetValue(Elsa3MigrationDiagnosticMetadataKeys.ComponentName, out var name) &&
                                                                name == dotNetName);
    }

    /// <summary>
    /// A custom global used as an object or a value is still a component, but its guidance promises no rewrite: a
    /// registered host function replaces only direct calls.
    /// </summary>
    [Theory]
    [InlineData("lookupCustomer.call(null, 1)", "lookupCustomer")]
    [InlineData("lookupCustomer`a`", "lookupCustomer")]
    [InlineData("[1].map(lookupCustomer)", "lookupCustomer")]
    public async Task A_custom_global_used_as_a_value_gets_guidance_without_a_rewrite_promise(string expression, string name)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal(name, missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.DoesNotContain("rewrites the call", missing.Guidance, StringComparison.Ordinal);
        Assert.Contains($"replaces only direct calls '{name}(...)'", missing.Guidance, StringComparison.Ordinal);
    }

    /// <summary>
    /// A custom global used as an object (a member root or a new target) is still a component, but no host function is an
    /// object: the guidance says to register each needed member as its own host function and call it directly, never to
    /// call the object directly.
    /// </summary>
    [Theory]
    [InlineData("myLib.format(1)", "myLib", "'acme.myLibFormat' for 'myLib.format'")]
    [InlineData("lookupCustomer.name", "lookupCustomer", "'acme.lookupCustomerName'")]
    [InlineData("new Foo()", "Foo", null)]
    [InlineData("myLib['format'](1)", "myLib", null)]
    public async Task A_custom_global_used_as_an_object_gets_member_function_guidance(string expression, string name, string? example)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal(name, missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.Contains("functions, not objects", missing.Guidance, StringComparison.Ordinal);
        Assert.Contains("rewrites only direct calls", missing.Guidance, StringComparison.Ordinal);
        Assert.DoesNotContain($"call '{name}(...)' directly", missing.Guidance, StringComparison.Ordinal);
        Assert.DoesNotContain("rewrites the call", missing.Guidance, StringComparison.Ordinal);
        if (example is not null)
            Assert.Contains(example, missing.Guidance, StringComparison.Ordinal);
    }

    // ---- Review round 5: arguments of refused calls, .NET types next to other refusals, order of writes, one per name ----

    /// <summary>
    /// A refused call's arguments are still visited (spec 1237 FR-016a): the custom globals they use are components too,
    /// and the outer refusal stays as it was.
    /// </summary>
    [Theory]
    [InlineData("foo(bar)", "foo", "bar")]
    [InlineData("foo(bar())", "foo", "bar")]
    [InlineData("getConfig(myFn())", "getConfig", "myFn")]
    [InlineData("streamToBytes(myFn())", "streamToBytes", "myFn")]
    [InlineData("foo(...bar)", "foo", "bar")]
    [InlineData("getFoo(bar())", "getFoo", "bar")]
    [InlineData("streamToBytes(x)", "streamToBytes", "x")]
    public async Task A_refused_calls_arguments_report_their_custom_globals(string expression, string outer, string inner)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var missing = result.Diagnostics.Where(diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing).ToArray();
        Assert.Equal(2, missing.Length);
        Assert.Equal(outer, missing[0].Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.Equal(inner, missing[1].Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
    }

    /// <summary>Calls refused on another ground (arity, an input expression, a getter with arguments) still report the custom globals their arguments use.</summary>
    [Theory]
    [InlineData("setOutcome(bar())", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("toJson(bar(1), 2)", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("isNullOrEmpty(bar(), 1)", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("getCorrelationId(bar())", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("setVariable('flag', bar())", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("setResult(bar())", Elsa3ImportDiagnosticCodes.ForbiddenCapability)]
    [InlineData("getInput(bar())", Elsa3ImportDiagnosticCodes.DynamicAccessor)]
    public async Task A_call_refused_on_another_ground_reports_its_arguments_custom_globals(string expression, string outerCode)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == outerCode);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("bar", missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
    }

    /// <summary>A generated getter called with arguments is refused, and its arguments still report their custom globals.</summary>
    [Fact]
    public async Task A_getter_called_with_arguments_reports_its_arguments_custom_globals()
    {
        var result = await ConvertTextAsync("getFlag(bar())", new Elsa3Variable { Id = "flag", Name = "Flag", TypeName = "Boolean" });

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability &&
                                                          diagnostic.Message.Contains("'getFlag' with arguments", StringComparison.Ordinal));
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("bar", missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
    }

    /// <summary>In a Run JavaScript body too, a refused call's arguments report their custom globals.</summary>
    [Theory]
    [InlineData("return foo(bar());")]
    [InlineData("setOutcome(bar()); return 1;")]
    [InlineData("setFlag(bar(), 2); return 1;")]
    public async Task A_refused_call_in_a_script_body_reports_its_arguments_custom_globals(string script)
    {
        var result = await ConvertScriptAsync(script);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing &&
                                                          diagnostic.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName] == "bar");
    }

    /// <summary>
    /// A .NET type next to another refusal is .NET usage (VF-IMP-012), never a component: the .NET-usage analysis runs on
    /// the failure paths too.
    /// </summary>
    [Theory]
    [InlineData("(() => { var u = new Uri('http://a'); undeclaredX = 1; return u.Host; })()")]
    [InlineData("(() => { undeclaredX = 1; return Uri.EscapeDataString('a'); })()")]
    public async Task A_dotnet_type_next_to_another_refusal_is_dotnet_usage_not_a_component(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.UnsupportedShape);
        Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
    }

    /// <summary>
    /// Sloppy-only syntax (a legacy octal literal, refused itself) does not hide .NET usage: the strict parse of the
    /// .NET-usage analysis fails, and the sloppy script re-analysis then reads the source as Elsa 3 parsed it, so a .NET
    /// type is still refused as .NET usage and never listed as a component, and the other custom globals still are.
    /// </summary>
    [Theory]
    [InlineData("(() => { const n = 010; return new StringBuilder().toString(); })()", null)]
    [InlineData("(() => { const n = 010; return Uri.EscapeDataString('a') + lookupCustomer(n); })()", "lookupCustomer")]
    public async Task A_dotnet_type_next_to_sloppy_only_syntax_is_dotnet_usage_not_a_component(string expression, string? component)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.UnsupportedShape);
        Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
        var components = result.Diagnostics
            .Where(diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing)
            .Select(diagnostic => diagnostic.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName])
            .ToArray();
        Assert.Equal(component is null ? [] : [component], components);
    }

    /// <summary>
    /// A .NET-style use of a listed component's result is .NET usage too: whatever host function takes the component
    /// over, its Elsa 4 result has no .NET members. It is refused on every path alike, whatever else the script does.
    /// </summary>
    [Theory]
    [InlineData("lookup(1).Format()", false)]
    [InlineData("lookup(1).Format() + DateTime.Now", true)]
    [InlineData("(() => { var c = lookup(1); return c.Name.ToUpper(); })()", false)]
    public async Task A_dotnet_use_of_a_listed_component_is_dotnet_usage_too(string expression, bool refusesDateTime)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("lookup", missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
        Assert.Equal(refusesDateTime, result.Diagnostics.Any(diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability &&
                                                                          diagnostic.Message.Contains("'DateTime'", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("var c = getCustomer(); return c.Name.ToUpper();", "getCustomer")]
    [InlineData("return lookup(1).Format();", "lookup")]
    [InlineData("return lookup(1).Format() + DateTime.Now;", "lookup")]
    public async Task A_dotnet_use_of_a_listed_component_in_a_script_is_dotnet_usage_too(string script, string component)
    {
        var result = await ConvertScriptAsync(script);

        Assert.False(result.Succeeded);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal(component, missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
    }

    /// <summary>With the component matched to a host function, the .NET-style use of its result is still refused.</summary>
    [Fact]
    public async Task A_dotnet_use_of_a_matched_component_is_dotnet_usage()
    {
        var result = await ConvertTextAsync("lookup(1).Format()", [new JavaScriptHostFunctionDeclaration("acme.lookup", _ => default)]);

        Assert.False(result.Succeeded);
        Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
    }

    /// <summary>
    /// A generated-getter shape that names no variable or input is the undeclared custom global it was: a change of a
    /// member of its result is no change of an ambient value, so it is listed as a component, not refused as a mutation.
    /// </summary>
    [Theory]
    [InlineData("(() => { getCustomer().name = 'x'; return 1; })()")]
    [InlineData("(() => { getCustomer().count++; return 1; })()")]
    public async Task A_member_change_of_an_unresolved_getter_lists_the_getter(string expression)
    {
        var result = await ConvertTextAsync(expression);

        AssertUnresolvedGetterChange(result);
    }

    [Theory]
    [InlineData("getCustomer().name = 'x'; return 1;")]
    [InlineData("getCustomer().count++; return 1;")]
    [InlineData("var c = getCustomer(); c.name = 'x'; return 1;")]
    public async Task A_member_change_of_an_unresolved_getter_in_a_script_lists_the_getter(string script)
    {
        var result = await ConvertScriptAsync(script);

        AssertUnresolvedGetterChange(result);
    }

    /// <summary>A getter that resolves to a variable is still an ambient value: changing its member in an expression is refused as that.</summary>
    [Fact]
    public async Task A_member_change_of_a_resolved_getter_is_an_ambient_mutation()
    {
        var result = await ConvertTextAsync("(() => { getCustomer().name = 'x'; return 1; })()",
            new Elsa3Variable { Id = "v", Name = "Customer", TypeName = "Object" });

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability &&
                                                          diagnostic.Message.StartsWith("JavaScript changes the value 'getCustomer()' returns", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
    }

    private static void AssertUnresolvedGetterChange(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result)
    {
        Assert.False(result.Succeeded);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("getCustomer", missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Message.StartsWith("JavaScript changes ", StringComparison.Ordinal));
    }

    /// <summary>A .NET type Elsa 3 put into the engine is refused as unavailable once, not again as .NET usage, next to another refusal.</summary>
    [Fact]
    public async Task An_unavailable_elsa3_global_next_to_another_refusal_is_not_refused_twice()
    {
        var result = await ConvertTextAsync("(() => { undeclaredX = 1; return DateTime.Now; })()");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability &&
                                                          diagnostic.Message.Contains("'DateTime'", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
    }

    /// <summary>
    /// A .NET-style use of a value that comes from a name already refused, through calls, constructions and a local, is
    /// not refused again as .NET usage: one problem, one refusal.
    /// </summary>
    [Theory]
    [InlineData("new Random(1).Next()", "'Random'")]
    [InlineData("Guid.Empty.ToString()", "'Guid'")]
    [InlineData("(() => { const r = new Random(); return r.Next(); })()", "'Random'")]
    [InlineData("moment().Format()", "'moment'")]
    public async Task A_dotnet_use_of_an_already_refused_value_is_not_refused_twice(string expression, string named)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability &&
                                                          diagnostic.Message.Contains(named, StringComparison.Ordinal));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
    }

    /// <summary>In a Run JavaScript body too, a .NET-style use of an already refused value is refused once.</summary>
    [Theory]
    [InlineData("return new Random(1).Next();")]
    [InlineData("const r = new Random(); return r.Next();")]
    [InlineData("return Guid.Empty.ToString();")]
    public async Task A_dotnet_use_of_an_already_refused_value_in_a_script_is_not_refused_twice(string script)
    {
        var result = await ConvertScriptAsync(script);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
    }

    /// <summary>A refused change of an ambient value still reports the custom globals of its assigned value and computed key.</summary>
    [Theory]
    [InlineData("variables.x = myFn(1)")]
    [InlineData("variables[myFn(1)] = 2")]
    [InlineData("variables.x += myFn(1)")]
    public async Task A_refused_ambient_mutation_reports_its_operands_custom_globals(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability &&
                                                          diagnostic.Message.StartsWith("JavaScript changes 'variables", StringComparison.Ordinal));
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("myFn", missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
    }

    [Theory]
    [InlineData("variables.flag = myFn(1); return 1;")]
    [InlineData("variables[myFn(1)] = 2; return 1;")]
    public async Task A_refused_ambient_mutation_in_a_script_reports_its_operands_custom_globals(string script)
    {
        var result = await ConvertScriptAsync(script);

        Assert.False(result.Succeeded);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("myFn", missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
    }

    /// <summary>
    /// Constructing an Elsa 3 global Elsa 4 does not have, or calling crypto.randomUUID, still reports the custom globals
    /// of the arguments, as the member form does, and the .NET-style use of the refused value is not refused again.
    /// </summary>
    [Theory]
    [InlineData("new DateTime(myFn(1))")]
    [InlineData("new Guid(myFn(1))")]
    [InlineData("new Random(myFn(1)).Next()")]
    [InlineData("DateTime.Parse(myFn(1))")]
    [InlineData("crypto.randomUUID(myFn(1))")]
    public async Task A_refused_construction_reports_its_arguments_custom_globals(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ForbiddenCapability);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("myFn", missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
    }

    [Theory]
    [InlineData("return new DateTime(myFn(1));")]
    [InlineData("return new Random(myFn(1)).Next();")]
    [InlineData("return crypto.randomUUID(myFn(1));")]
    public async Task A_refused_construction_in_a_script_reports_its_arguments_custom_globals(string script)
    {
        var result = await ConvertScriptAsync(script);

        Assert.False(result.Succeeded);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("myFn", missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
    }

    /// <summary>A with statement hides only the names used in its body: the script's other custom globals are still listed.</summary>
    [Theory]
    [InlineData("(() => { var r = lookup(1); with ({ a: 1 }) { r += a; } return r; })()")]
    [InlineData("(() => { var r = 0; with ({ a: 1 }) { r += inner(a); } return r + lookup(1); })()")]
    public async Task A_with_statement_hides_only_the_names_in_its_body(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.UnsupportedShape &&
                                                          diagnostic.Message.Contains("with statement", StringComparison.Ordinal));
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("lookup", missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
    }

    [Fact]
    public async Task A_with_statement_in_a_script_hides_only_the_names_in_its_body()
    {
        var result = await ConvertScriptAsync("var r = lookup(1); with ({ a: 1 }) { r += inner(a); } return r;");

        Assert.False(result.Succeeded);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("lookup", missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
    }

    /// <summary>
    /// Sloppy-only syntax (a legacy octal literal, refused itself) does not change the .NET-usage result: a .NET-style
    /// member root is .NET usage, not a component, as without that syntax, and the other custom globals stay listed.
    /// </summary>
    [Theory]
    [InlineData("(() => { const n = 010; return myLib.Format(1); })()", null)]
    [InlineData("(() => { return myLib.Format(1); })()", null)]
    [InlineData("(() => { const n = 010; return Int32.Parse('1') + lookup(n); })()", "lookup")]
    [InlineData("(() => { const n = 1; undeclaredX = 1; return Int32.Parse('1') + lookup(n); })()", "lookup")]
    public async Task Sloppy_only_syntax_keeps_the_dotnet_usage_refusal(string expression, string? component)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
        var components = result.Diagnostics
            .Where(diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing)
            .Select(diagnostic => diagnostic.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName])
            .ToArray();
        string[] expected = component is null ? [] : [component];
        Assert.Equal(expected, components);
    }

    [Theory]
    [InlineData("const n = 010; return myLib.Format(1);", null)]
    [InlineData("const n = 010; return Int32.Parse('1') + lookup(n);", "lookup")]
    public async Task Sloppy_only_syntax_in_a_script_keeps_the_dotnet_usage_refusal(string script, string? component)
    {
        var result = await ConvertScriptAsync(script);

        Assert.False(result.Succeeded);
        Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DotNetMemberUsage);
        var components = result.Diagnostics
            .Where(diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing)
            .Select(diagnostic => diagnostic.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName])
            .ToArray();
        string[] expected = component is null ? [] : [component];
        Assert.Equal(expected, components);
    }

    /// <summary>
    /// A name the script reads before its first write, or in the right side of the assignment that writes it, was an
    /// Elsa 3 custom global: it stays a component next to the undeclared-write refusal.
    /// </summary>
    [Theory]
    [InlineData("(() => { foo = foo || {}; foo.a = 1; return foo; })()", "foo")]
    [InlineData("(() => { const r = helper(); helper = function () { return 1; }; return r; })()", "helper")]
    [InlineData("(() => { const before = cache; cache = 1; return before; })()", "cache")]
    public async Task A_name_read_before_the_scripts_own_write_stays_a_component(string expression, string name)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.UnsupportedShape &&
                                                          diagnostic.Message.Contains("never declares", StringComparison.Ordinal));
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal(name, missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
    }

    /// <summary>One diagnostic per component name, across calls and value uses, with the direct call's guidance when any use is one.</summary>
    [Theory]
    [InlineData("foo(foo)")]
    [InlineData("[1].map(foo).concat(foo(1))")]
    [InlineData("foo.bar + foo(1) + foo(2)")]
    [InlineData("foo(1) + foo(2) + foo")]
    public async Task A_missing_global_used_more_than_once_is_reported_once_with_the_call_guidance(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("foo", missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.Contains("rewrites the call", missing.Guidance, StringComparison.Ordinal);
    }

    /// <summary>Without a direct call, an object use's guidance wins over a value use's.</summary>
    [Fact]
    public async Task A_missing_global_used_as_a_value_and_an_object_gets_the_object_guidance()
    {
        var result = await ConvertTextAsync("[1].map(myLib).concat(myLib.format(1))");

        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Contains("functions, not objects", missing.Guidance, StringComparison.Ordinal);
    }

    /// <summary>A direct call keeps the guidance that registering the host function converts it.</summary>
    [Fact]
    public async Task A_directly_called_custom_global_keeps_the_rewrite_guidance()
    {
        var result = await ConvertTextAsync("lookupCustomer(1)");

        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Contains("rewrites the call", missing.Guidance, StringComparison.Ordinal);
    }

    /// <summary>
    /// A block function only shadows the global inside the script or function body that encloses its block (Annex B);
    /// elsewhere the name is the Elsa 3 custom global it was.
    /// </summary>
    [Theory]
    [InlineData("(() => { function a() { if (true) { function lookupCustomer() {} } } function b() { return lookupCustomer(1); } return b(); })()")]
    [InlineData("(() => { if (true) { function lookupCustomer() {} } })(); (() => lookupCustomer(1))()")]
    [InlineData("(() => { if (true) { function lookupCustomer() {} } })(); (() => lookupCustomer)()")]
    public async Task A_name_used_outside_the_body_of_a_block_function_is_a_missing_host_function(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal("lookupCustomer", missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.UnsupportedShape);
    }

    /// <summary>A use in a nested function of the block function's enclosing body still saw the function in Elsa 3.</summary>
    [Fact]
    public async Task A_block_function_used_in_a_nested_function_of_its_body_is_refused_with_the_move()
    {
        var result = await ConvertTextAsync("(() => { if (true) { function helper() { return 1; } } const f = () => helper(); return f(); })()");

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.UnsupportedShape);
        Assert.Contains("outside the block", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
    }

    /// <summary>
    /// Annex B with a var of the same name: Elsa 3 assigned the block function to the var when the block ran, Elsa 4's
    /// strict mode leaves the var alone, so the declaration is refused with the move.
    /// </summary>
    [Theory]
    [InlineData("(() => { var helper; if (true) { function helper() { return 1; } } return helper(); })()")]
    [InlineData("(() => { var helper = 2; { function helper() { return 1; } } return helper; })()")]
    [InlineData("(() => { if (true) { function helper() { return 1; } } var helper; return helper(); })()")]
    public async Task A_block_function_over_a_var_of_its_name_is_refused_with_the_move(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.UnsupportedShape);
        Assert.Contains("'helper'", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("with var", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("top of the script", refusal.Guidance, StringComparison.Ordinal);
    }

    /// <summary>A parameter of the block function's name stops Annex B in Elsa 3 too, so the function stays block-scoped in both.</summary>
    [Fact]
    public async Task A_block_function_over_a_parameter_of_its_name_converts()
    {
        var result = await ConvertTextAsync("((helper) => { if (true) { function helper() { return 1; } } return helper; })(2)");

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    /// <summary>
    /// Annex B with a declaration of the same name in an enclosing scope: Elsa 3 resolved a use outside the block, in the
    /// enclosing function, to the block's function (or undefined); Elsa 4's strict mode resolves it to the outer
    /// declaration. The block function is refused with the move.
    /// </summary>
    [Theory]
    [InlineData("(() => { function outer() { if (true) { function h() {} } return h; } var h = 1; return outer(); })()")]
    [InlineData("(() => { function outer() { if (true) { function h() {} } return h; } let h = 1; return outer(); })()")]
    [InlineData("(() => { function outer() { if (true) { function h() {} } return () => h; } const h = 1; return outer()(); })()")]
    [InlineData("(() => { function outer() { if (true) { function h() {} } return h; } function h() {} return outer(); })()")]
    [InlineData("(() => { function outer() { if (true) { function h() {} } return h; } class h {} return outer(); })()")]
    [InlineData("(() => { function outer() { var h = 1; { { function h() {} } } return h; } return outer(); })()")]
    [InlineData("(() => { function outer() { function h() { return 1; } if (true) { function h() {} } return h; } return outer(); })()")]
    [InlineData("((h) => { function outer() { if (true) { function h() {} } return h; } return outer(); })(1)")]
    public async Task A_block_function_over_an_outer_declaration_of_its_name_is_refused_with_the_move(string expression)
    {
        var result = await ConvertTextAsync(expression);

        AssertBlockFunctionOverOuterDeclaration(result);
    }

    [Theory]
    [InlineData("function outer(c) { if (c) { function h() {} } return h; } var h = 1; return outer(true);")]
    [InlineData("function outer(c) { switch (c) { case 1: function h() {} } return h; } let h = 1; return outer(1);")]
    [InlineData("function h() { return 1; } if (true) { function h() {} } return h;")]
    public async Task A_block_function_over_an_outer_declaration_in_a_script_is_refused_with_the_move(string script)
    {
        var result = await ConvertScriptAsync(script);

        AssertBlockFunctionOverOuterDeclaration(result);
    }

    /// <summary>
    /// A let, const or class of the block function's name in its enclosing body (or a block between) stopped Annex B in
    /// Elsa 3 too: a use outside the block read that declaration in both engines, so it converts (FR-026).
    /// </summary>
    [Theory]
    [InlineData("const h = 1; if (true) { function h() {} } return h;")]
    [InlineData("let h = 1; if (true) { function h() {} } return h;")]
    [InlineData("class h {} if (true) { function h() {} } return typeof h;")]
    [InlineData("function outer() { let h = 1; { { function h() {} } return h; } } return outer();")]
    public async Task A_block_function_over_a_lexical_declaration_in_its_body_in_a_script_converts(string script)
    {
        var result = await ConvertScriptAsync(script);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    [Theory]
    [InlineData("(() => { const h = 1; if (true) { function h() {} } return h; })()")]
    [InlineData("(() => { let h = 1; if (true) { function h() {} } return h; })()")]
    [InlineData("(() => { function outer() { let h = 1; { { function h() {} } return h; } } return outer(); })()")]
    public async Task A_block_function_over_a_lexical_declaration_in_its_body_converts(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    /// <summary>A block function used only inside its block is the same function in Elsa 3 and Elsa 4, whatever an outer scope declares.</summary>
    [Theory]
    [InlineData("(() => { function outer() { if (true) { function h() { return 1; } return h(); } return 0; } var h = 1; return outer() + h; })()")]
    [InlineData("(() => { function outer(h) { if (true) { function h() { return 1; } } return h; } var h = 1; return outer(2) + h; })()")]
    public async Task A_block_function_used_only_inside_its_block_converts_over_an_outer_declaration(string expression)
    {
        var result = await ConvertTextAsync(expression);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    [Fact]
    public async Task A_block_function_used_only_inside_its_block_in_a_script_converts_over_an_outer_declaration()
    {
        var result = await ConvertScriptAsync("function outer() { if (true) { function h() { return 1; } return h(); } return 0; } var h = 1; return outer() + h;");

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    private static void AssertBlockFunctionOverOuterDeclaration(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result)
    {
        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.UnsupportedShape);
        Assert.Contains("'h'", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("top of the script", refusal.Guidance, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
    }

    /// <summary>A delete operand reads no value: no component (the strict-mode parse refuses the delete itself).</summary>
    [Fact]
    public async Task A_delete_operand_is_no_missing_host_function()
    {
        var result = await ConvertTextAsync("(() => { delete lookupX; return 1; })()");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.UnsupportedShape);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
    }

    /// <summary>A refused Elsa 3 built-in read as a value gets the built-in's own guidance, as its call does.</summary>
    [Theory]
    [InlineData("(() => { const g = getConfig; return g('Key'); })()", "getConfig", "workflow input")]
    [InlineData("[1].map(streamToBytes)", "streamToBytes", "activity")]
    public async Task A_refused_builtin_read_as_a_value_gets_its_own_guidance(string expression, string named, string guidance)
    {
        var result = await ConvertTextAsync(expression);

        Assert.False(result.Succeeded);
        var missing = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Equal(named, missing.Metadata[Elsa3MigrationDiagnosticMetadataKeys.ComponentName]);
        Assert.Contains($"'{named}'", missing.Message, StringComparison.Ordinal);
        Assert.Contains(guidance, missing.Guidance, StringComparison.Ordinal);
        Assert.Contains($"replaces only direct calls '{named}(...)'", missing.Guidance, StringComparison.Ordinal);
    }

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertTextAsync(string expression, params Elsa3Variable[] variables) =>
        ConvertTextAsync(expression, [], variables);

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertTextAsync(
        string expression,
        IReadOnlyList<JavaScriptHostFunctionDeclaration> hostFunctions,
        params Elsa3Variable[] variables) =>
        ConversionServices.ConvertAsync(
            RealActivityCatalog.Create(),
            ConversionServices.Definition(Sequence("root", Activity("node", "Elsa.WriteHttpResponse", ("content", Expression("JavaScript", expression, "Object")))), variables: variables),
            configure: services =>
            {
                foreach (var hostFunction in hostFunctions)
                    services.AddSingleton(hostFunction);
            });

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertScriptAsync(string script) =>
        ConversionServices.ConvertAsync(
            RealActivityCatalog.Create(),
            ConversionServices.Definition(Sequence("root", Activity("calc", "Elsa.RunJavaScript", ("script", Literal(script)))),
                variables: [new Elsa3Variable { Id = "flag", Name = "flag", TypeName = "Boolean" }]));

    private static ExpressionDefinition ReadExpression(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result)
    {
        var argument = Input(Node(result.Value!.State, "node"), "Body");
        return (argument.Value.Value is JsonElement element ? element : JsonSerializer.SerializeToElement(argument.Value.Value))
            .Deserialize<ExpressionDefinition>(Elsa.Serialization.Core.JsonBaseline.Options)!;
    }
}
