using Elsa.Activities.Scripting.Activities;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed partial class WorkflowExecutableCompilerTests
{
    [Theory]
    [InlineData("1;", true, true)]
    [InlineData("function helper() { return 1; } helper();", true, true)]
    [InlineData("const helper = () => { return 1; }; helper();", true, true)]
    [InlineData("function helper() { return 1; } return helper();", true, false)]
    [InlineData("if (args.flag) return 1;", true, false)]
    [InlineData("1;", false, false)]
    public async Task Only_a_consumed_body_result_requires_a_return_in_the_activity_body(string body, bool bound, bool refused)
    {
        var services = new ServiceCollection(); new JavaScriptFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        var root = new ActivityNode("script", typeof(RunJavaScript).FullName!,
            [new("script", ArgumentValue.FromClr(body, "Literal"), null, null, null, null)], bound
                ? [new("result", new ArgumentValue(JsonSerializer.SerializeToElement(new { referenceKey = "captured", declaringScopeId = "workflow" }), "Variable"), null, null, null, null)] : []);
        var compile = SecretBindingCompilerFixture.CompileAsync(root, [typeof(RunJavaScript)],
            variables: [new("captured", "captured", new("Any"), null, null)], includeDeclaredInputDefaults: true,
            scriptOutcomeAnalyzer: provider.GetRequiredService<IJavaScriptScriptOutcomeAnalyzer>());
        if (refused) Assert.Contains("VF-UNDEF-001", (await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => compile)).Message);
        else await compile;
    }

    [Theory]
    [InlineData("String", false, "Literal")]
    [InlineData("Int32", false, "Literal")]
    [InlineData("Int32", true, "LITERAL")]
    [InlineData("DateTime", false, "literal")]
    public async Task SetOutput_writes_null_to_an_output_of_any_type_and_uses_its_declared_type(string alias, bool policy, string syntax)
    {
        var root = new ActivityNode("set", "", [
            new("name", ArgumentValue.FromClr("count", syntax), null, null, null, null),
            new("value", new ArgumentValue(JsonSerializer.SerializeToElement<object?>(null), "Literal"), null, null, null, null)], [])
            { Intrinsic = new(AuthoredWorkflowIntrinsicKind.SetOutput, new(alias == "String" ? "Int32" : "Any")) };
        var version = WorkflowVersion(root);
        version.State = version.State! with { Outputs = [new("count", "count", new(alias), null, "Count", null, false)],
            StrategyOptions = new() { NullHandling = new() { DefaultOnNull = policy } } };
        var compiler = TestCompiler.Create(new FakeVersionStore(version), new FakeActivityVersionStore([]), _activityStructureService, TestWellKnownTypeRegistry.Create());
        var executable = await compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow));
        Assert.Equal(alias, executable.RootActivity.InputBindings["value"].TargetType.Alias);
        Assert.Equal(ValuePresence.ExplicitNull, executable.RootActivity.InputBindings["value"].Literal!.Presence);
    }

    /// <summary>#6466, ADR 0045 section 2: an authored member accepts null whatever its type, so none needs a declared default.</summary>
    [Theory]
    [InlineData("DateTime")]
    [InlineData("DateTimeOffset")]
    [InlineData("DateOnly")]
    [InlineData("TimeOnly")]
    [InlineData("TimeSpan")]
    [InlineData("Guid")]
    [InlineData("Int32")]
    [InlineData("Boolean")]
    [InlineData("String")]
    public async Task An_optional_workflow_input_of_any_type_publishes_without_a_default(string alias)
    {
        var version = WorkflowVersion(Node("consumer", Text("first")), inputs: [WorkflowInput("expiresAt", new(alias), false)]);

        var executable = await Compiler(version).CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var input = Assert.Single(executable.InputContract!.Inputs);
        Assert.False(input.DefaultValue.HasValue);
    }

    [Theory]
    [InlineData("DateTime")]
    [InlineData("Guid")]
    [InlineData("Int32")]
    [InlineData("Boolean")]
    [InlineData("String")]
    public async Task A_variable_of_any_type_publishes_without_a_default_and_gets_no_invented_value(string alias)
    {
        var version = WorkflowVersion(Node("consumer", Text("first")), variables: [new("expiresAt", "expiresAt", new(alias), null, null)]);

        var executable = await Compiler(version).CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Null(Assert.Single(executable.WorkflowVariables).InitialBinding);
    }

    [Fact]
    public async Task Required_workflow_input_with_a_default_is_refused_before_compilation()
    {
        var version = WorkflowVersion(Node("consumer", Text("first")));
        version.State = version.State! with { Inputs = [WorkflowInput("value", new("String"), true, JsonSerializer.SerializeToElement("default"), "Literal")] };
        var compiler = TestCompiler.Create(new FakeVersionStore(version), new FakeActivityVersionStore([_writeLineActivity]), _activityStructureService, TestWellKnownTypeRegistry.Create());
        var error = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => compiler.CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());
        Assert.Contains("VF-ACT-014", error.Message);
    }
}
