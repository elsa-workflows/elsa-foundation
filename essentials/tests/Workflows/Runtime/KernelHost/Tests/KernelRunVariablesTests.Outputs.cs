using System.Text;
using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Kernel.Foundation.Contracts;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.TestSupport.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed partial class KernelRunVariablesTests
{
    [Fact]
    public async Task An_output_that_a_sensitive_value_reached_is_redacted_and_the_other_outputs_are_shown()
    {
        var executable = Executable(Sequence("root",
                SetOutput("leak", "Leak", VariableRead("value", "v-token")),
                SetOutput("total", "Total", Literal("value", 3, "Int32"))),
            new RuntimeVariableDeclaration("v-token", "Token", new ValueTypeDescriptor("String"), Sensitive));
        using var shell = await ShellAsync(EndedWithOutputs(executable), executable, values: true);

        var view = await DetailsAsync(shell, "ended");

        Assert.Equal(["Leak=The value is sensitive.", "Total=3"], Outputs(view));
        Assert.DoesNotContain(Canary, JsonSerializer.Serialize(view), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_outputs_of_a_run_whose_activity_is_no_longer_installed_are_redacted_because_one_may_be_sensitive()
    {
        var executable = Executable(Sequence("root", Node("gone", "Acme.Removed", [])));
        using var shell = await ShellAsync(EndedWithOutputs(executable), executable, values: true);

        var view = await DetailsAsync(shell, "ended");

        const string reason = "The host no longer has everything this workflow uses, so it cannot tell whether the value is sensitive.";
        Assert.Equal([$"Leak={reason}", $"Total={reason}"], Outputs(view));
        Assert.DoesNotContain(Canary, JsonSerializer.Serialize(view), StringComparison.Ordinal);
    }

    private static Reads EndedWithOutputs(WorkflowExecutable executable) =>
        new((Run("ended", ActorStatus.Finished, executable.Identity.ArtifactId, endedAt: 2_000), "{}"))
        {
            TerminalOutput = new(2_000, """["Leak","Total"]""", false, Encoding.UTF8.GetBytes($$"""{"Leak":"{{Canary}}","Total":3}"""))
        };
}
