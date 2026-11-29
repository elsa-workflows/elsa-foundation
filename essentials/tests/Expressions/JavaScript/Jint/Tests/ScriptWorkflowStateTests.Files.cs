using System.Text.Json;
using Xunit;

namespace Elsa.Expressions.JavaScript.Jint.Tests;

/// <summary>
/// Spec 1247 D3: a file read again through workflowState.getOutput raises no result bound; only each distinct file's
/// content may leave beyond the result limit.
/// </summary>
public sealed partial class ScriptWorkflowStateTests
{
    [Fact]
    public async Task Reading_a_file_output_again_does_not_raise_the_result_limit()
    {
        var state = new State();
        state.SetOutput("f", JsonSerializer.SerializeToElement(
            Elsa.Primitives.Models.WorkflowFile.FromBytes("doc", "big.bin", null, new byte[600_000]), Elsa.Serialization.Core.JsonBaseline.Options));

        var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
            Evaluate("const a = []; for (let i = 0; i < 40; i++) a.push(workflowState.getOutput('f')); return a;", state));

        Assert.Contains("exceeds the configured limit", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_output_read_once_is_returned_with_its_content()
    {
        var state = new State();
        state.SetOutput("f", JsonSerializer.SerializeToElement(
            Elsa.Primitives.Models.WorkflowFile.FromBytes("doc", "big.bin", null, new byte[600_000]), Elsa.Serialization.Core.JsonBaseline.Options));

        var result = await Evaluate("return workflowState.getOutput('f');", state);

        Assert.Equal(800_000, result!.Value.GetProperty("content").GetString()!.Length);
    }
}
