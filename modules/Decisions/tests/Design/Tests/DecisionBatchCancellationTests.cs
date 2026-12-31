using Elsa.Decisions.Core;
using Elsa.Decisions.Persistence.Core;

namespace Elsa.Decisions.Design.Tests;

public sealed class DecisionBatchCancellationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelling_the_last_case_leaves_the_entire_batch_available_for_retry(bool cancelCaller)
    {
        using var cancellation = new CancellationTokenSource();
        await using var fixture = await Fixture.Create(evaluator: new CancelSecondCase(cancellation));
        var caller = fixture.Caller;
        var asset = await fixture.Service.SaveAsync(caller, null, new("create", "Cancellation", Fixture.Xml));
        var first = await fixture.Service.SaveCaseAsync(caller, asset.Id, null,
            new("save", "Small amount", Fixture.Input("1"), "Success", Fixture.Expected("Automatic")));
        var last = await fixture.Service.SaveCaseAsync(caller, asset.Id, null,
            new("save-last", "Large amount", Fixture.Input("1001"), "Success", Fixture.Expected("Manager")));
        var request = new TestDecisionRequest("run", asset.SourceHash,
            [new(first.Id, first.Revision), new(last.Id, last.Revision)], asset.Revision);
        var callerToken = cancelCaller ? cancellation.Token : CancellationToken.None;

        var failure = await Record.ExceptionAsync(async () => await fixture.Service.TestAsync(caller, asset.Id, request, callerToken));

        Assert.Empty(await fixture.Reader.ListRunsAsync(caller.TenantId, asset.Id));
        Assert.Null(await fixture.Reader.FindOperationAsync(new(caller.TenantId, caller.SubjectId, request.OperationId)));
        if (cancelCaller)
            Assert.Equal(callerToken, Assert.IsAssignableFrom<OperationCanceledException>(failure).CancellationToken);
        else
            Assert.Equal("cancelled", Assert.IsType<DecisionDesignException>(failure).Code);

        var retry = await fixture.Service.TestAsync(caller, asset.Id, request);
        Assert.True(retry.Passed);
        Assert.Equal(2, retry.Comparisons.Count);
        Assert.Single(await fixture.Reader.ListRunsAsync(caller.TenantId, asset.Id));
    }

    private sealed class CancelSecondCase(CancellationTokenSource cancellation) : IDecisionEvaluator
    {
        private readonly DecisionEngine _engine = new();
        private int _calls;

        public DecisionEvaluation Evaluate(DecisionArtifact artifact, IReadOnlyDictionary<string, DecisionValue> inputs,
            int operationBudget = 1_000_000, CancellationToken cancellationToken = default)
        {
            if (++_calls != 2)
                return _engine.Evaluate(artifact, inputs, operationBudget, cancellationToken);

            cancellation.Cancel();
            return _engine.Evaluate(artifact, inputs, operationBudget, cancellation.Token);
        }
    }
}
