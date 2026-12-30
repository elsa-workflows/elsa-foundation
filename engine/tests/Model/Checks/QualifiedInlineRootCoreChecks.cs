using WorkflowActorType = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using WorkflowContributions = Elsa.Workflows.Engine.Actors.WorkflowContributions;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class QualifiedInlineRootCoreChecks
{
    internal static async Task<int> RunAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var pure = Wf.Workflow("inline-finish", TestWf.WriteLine("write", "selected body"));
        pure = new Workflow(pure.Id, pure.Root) { ExecutableSelection = "exact-material" };
        var alternate = Wf.Workflow(pure.Id, TestWf.WriteLine("write", "wrong registry body"));
        alternate = new Workflow(alternate.Id, alternate.Root) { ExecutableSelection = pure.ExecutableSelection };
        var waiting = Wf.Workflow("inline-wait", TestWf.Sequence("sequence", TestWf.WriteLine("write", "waiting once"), TestWf.Event("event", "finish")));
        waiting = new Workflow(waiting.Id, waiting.Root) { ExecutableSelection = "exact-wait-material" };
        var shortWait = Wf.Workflow("inline-short", TestWf.Sequence("sequence", TestWf.Delay("delay", 100), TestWf.WriteLine("write", "short wait finished")));
        shortWait = new Workflow(shortWait.Id, shortWait.Root) { ExecutableSelection = "exact-short-wait" };
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(alternate).Add(waiting).Add(shortWait), new NativeOptions());
        var actor = new WorkflowActorType([model]);
        var permittedStarts = new[] { pure, waiting, shortWait }.ToDictionary(
            workflow => WorkflowActorType.Start(NativeExecutionModel.Start(workflow, Modes.Ephemeral)).TypeData,
            StringComparer.Ordinal);

        using var trace = new StringWriter();
        var previous = WriteLine.Out;
        WriteLine.Out = trace;
        try
        {
            return await InlineMemoryChecks.RunAsync(actor, WorkflowContributions.Supported.ToArray(), pure, waiting, shortWait,
                workflow => WorkflowActorType.Start(NativeExecutionModel.Start(workflow, Modes.Ephemeral)),
                model.CaptureInlineMaterial, MatchesMaterial,
                () => new NativeExecutionModel(new WorkflowRegistry().Add(pure), new NativeOptions()).CaptureInlineMaterial(pure),
                MaximumInput, trace, token);
        }
        finally { WriteLine.Out = previous; }

        bool MatchesMaterial(StartSpec start, object material) =>
            start.Model == WorkflowActorType.ActorType && permittedStarts.TryGetValue(start.Definition, out var selected) &&
            model.MatchesInlineMaterial(material, selected.Id, selected.Definition, selected.ExecutableSelection);
    }

    internal static string MaximumInput()
    {
        const string prefix = "{\"Mode\":\"Ephemeral\",\"Input\":{\"padding\":\"";
        const string suffix = "\"}}";
        return string.Create(InlineMemoryChecks.StartContentBytes, (prefix, suffix), (destination, parts) =>
        {
            parts.prefix.CopyTo(destination);
            destination[parts.prefix.Length..^parts.suffix.Length].Fill('a');
            parts.suffix.CopyTo(destination[^parts.suffix.Length..]);
        });
    }
}
