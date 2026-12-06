using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed partial class WorkflowExecutableCompilerTests
{
    [Theory]
    [InlineData(AuthoredWorkflowIntrinsicKind.Control, "outcome")]
    [InlineData(AuthoredWorkflowIntrinsicKind.SetOutput, "name")]
    [InlineData(AuthoredWorkflowIntrinsicKind.Finish, "outcome")]
    public async Task Intrinsic_keys_accept_nonblank_literals(AuthoredWorkflowIntrinsicKind kind, string key)
    {
        var root = IntrinsicInputNode(kind, key, "approved", "Literal");
        var executable = await Compiler(WorkflowVersion(root)).CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        var binding = executable.RootActivity.InputBindings[key];
        Assert.Equal(RuntimeInputBindingSource.Literal, binding.Source);
        Assert.Equal(ValuePresence.Present, binding.Literal!.Presence);
        Assert.Equal("approved", binding.Literal.InlineValue!.Value.GetString());
        if (kind == AuthoredWorkflowIntrinsicKind.SetOutput)
            Assert.Equal("value", executable.RootActivity.InputBindings["value"].Literal!.InlineValue!.Value.GetString());
    }

    [Theory]
    [InlineData(AuthoredWorkflowIntrinsicKind.Control, "outcome", "", "Literal")]
    [InlineData(AuthoredWorkflowIntrinsicKind.Control, "outcome", " \t", "Literal")]
    [InlineData(AuthoredWorkflowIntrinsicKind.Control, "outcome", "'approved'", "JavaScript")]
    [InlineData(AuthoredWorkflowIntrinsicKind.SetOutput, "name", "", "Literal")]
    [InlineData(AuthoredWorkflowIntrinsicKind.SetOutput, "name", " \t", "Literal")]
    [InlineData(AuthoredWorkflowIntrinsicKind.SetOutput, "name", "'approved'", "JavaScript")]
    [InlineData(AuthoredWorkflowIntrinsicKind.Finish, "outcome", "", "Literal")]
    [InlineData(AuthoredWorkflowIntrinsicKind.Finish, "outcome", " \t", "Literal")]
    public async Task Intrinsic_keys_reject_blank_literals_and_literal_only_keys_reject_expressions(
        AuthoredWorkflowIntrinsicKind kind, string key, string value, string syntax)
    {
        var root = IntrinsicInputNode(kind, key, value, syntax);
        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            Compiler(WorkflowVersion(root)).CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains($"requires a non-blank literal '{key}'", exception.Message, StringComparison.Ordinal);
        Assert.Contains(root.NodeId, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Object", null)]
    [InlineData("Object", "")]
    [InlineData("Default", null)]
    [InlineData("Default", "")]
    public async Task Finish_rejects_null_or_empty_literal_like_outcomes_at_publication(string syntax, string? value)
    {
        var root = IntrinsicInputNode(AuthoredWorkflowIntrinsicKind.Finish, "outcome", value, syntax);
        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            Compiler(WorkflowVersion(root)).CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("outcome", exception.Message, StringComparison.Ordinal);
        Assert.Contains(root.NodeId, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\" \\t\"")]
    public async Task Finish_rejects_json_encoded_blank_object_outcomes_as_literals(string json)
    {
        var root = IntrinsicInputNode(AuthoredWorkflowIntrinsicKind.Finish, "outcome", json, "Object");
        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            Compiler(WorkflowVersion(root)).CompileAsync(NewRequest(DateTimeOffset.UtcNow)).AsTask());

        Assert.Contains("requires a non-blank literal 'outcome'", exception.Message, StringComparison.Ordinal);
        Assert.Contains(root.NodeId, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("'approved'")]
    [InlineData("null")]
    public async Task Finish_accepts_computed_outcomes_as_nonliteral_bindings(string expression)
    {
        var root = IntrinsicInputNode(AuthoredWorkflowIntrinsicKind.Finish, "outcome", expression, "JavaScript");
        var executable = await Compiler(WorkflowVersion(root)).CompileAsync(NewRequest(DateTimeOffset.UtcNow));

        Assert.Equal(WorkflowIntrinsicKind.Finish, executable.RootActivity.IntrinsicKind);
        var binding = executable.RootActivity.InputBindings["outcome"];
        Assert.Equal(RuntimeInputBindingSource.Expression, binding.Source);
        Assert.Null(binding.Literal);
        Assert.NotNull(binding.Expression);
        Assert.Equal("JavaScript", binding.Expression.Language);
        Assert.Equal(expression, binding.Expression.Expression);
    }

    private static ActivityNode IntrinsicInputNode(AuthoredWorkflowIntrinsicKind kind, string key, string? value, string syntax)
    {
        var inputs = new List<ArgumentState>
        {
            new(key, ArgumentValue.FromClr(value, syntax), null, null, null, null)
        };
        if (kind == AuthoredWorkflowIntrinsicKind.SetOutput)
            inputs.Add(new("value", ArgumentValue.FromClr("value", "Literal"), null, null, null, null));

        return new ActivityNode("intrinsic", "", inputs, [])
        {
            Intrinsic = new(kind, kind == AuthoredWorkflowIntrinsicKind.SetOutput ? new("String") : null)
        };
    }
}
