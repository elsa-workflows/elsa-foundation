using Elsa.Workflows.Design.CodeGeneration.Generated;
using Elsa.Workflows.Design.Core.Authoring;

namespace HelloElsa;

public sealed record HelloRequest(string Name);

public sealed class HelloWorkflow : WorkflowDefinition<HelloRequest, string>
{
    protected override void Build(IWorkflowBuilder<HelloRequest, string> workflow)
    {
        var greeting = workflow.Sequence.Greet(name: workflow.From(request => request.Name));
        workflow.Sequence.WriteLine(text: greeting.Result);
        workflow.Return(greeting.Result);
    }
}
