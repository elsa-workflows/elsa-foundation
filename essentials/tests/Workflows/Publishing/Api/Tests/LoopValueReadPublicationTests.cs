using Elsa.Activities.ControlFlow;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ForActivity = Elsa.Activities.For.Activities.For;

namespace Elsa.Workflows.Publishing.Api.Tests;

/// <summary>#6932: a Set step in a loop's body reads the loop's current value like any other variable it can see.</summary>
public sealed class LoopValueReadPublicationTests
{
    [Fact]
    public async Task A_set_step_in_a_loop_body_reads_the_current_value_of_the_loop()
    {
        var set = new ActivityNode("keep", "elsa.intrinsic.set@1",
            [new ArgumentState(WorkflowIntrinsicInputKeys.Value, ArgumentValue.FromClr(new VariableReference("index", "loop"), "Variable"), null, null, null, null)], [])
        {
            Intrinsic = new(AuthoredWorkflowIntrinsicKind.Set, new TypeReference("Int32"), new VariableReference("last", VariableReference.WorkflowScopeId))
        };
        var loop = SecretBindingCompilerFixture.Node(typeof(ForActivity)) with
        {
            NodeId = "loop",
            Structure = new(ForActivity.StructureKind, ForActivity.StructureSchemaVersion, JsonConversionContract.SerializeToElement(new { body = set }))
        };

        var executable = await SecretBindingCompilerFixture.CompileAsync(loop, [typeof(ForActivity)],
            variables: [new("last", "Last", new TypeReference("Int32"), null, null)], includeDeclaredInputDefaults: true, structures: LoopStructures());

        var binding = executable.NodesById["keep"].InputBindings[WorkflowIntrinsicInputKeys.Value];
        Assert.Equal(("index", "loop"), (binding.Variable!.VariableKey, binding.Variable.DeclaringScopeId));
        Assert.Equal("Int32", binding.TargetType.Alias);
    }

    private static DefaultActivityStructureService LoopStructures()
    {
        var services = new ServiceCollection();
        new ActivitiesControlFlowFeature().ConfigureServices(services);
        return new(services.BuildServiceProvider().GetServices<IActivityStructureHandler>());
    }
}
