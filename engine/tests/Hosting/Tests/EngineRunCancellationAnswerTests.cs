using Elsa.Workflows.Runtime.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>#6212: a cancellation whose Terminate may already be sent answers 503, which Studio reads as unconfirmed.</summary>
public sealed class EngineRunCancellationAnswerTests
{
    [Theory]
    [InlineData(EngineRunCancellation.UnsettledDetail)]
    [InlineData(EngineRunCancellation.ChangedDetail)]
    public void An_unconfirmed_cancellation_answers_503_with_a_problem_detail(string detail)
    {
        var problem = Assert.IsType<ProblemHttpResult>(EngineRunCancellation.Unconfirmed(detail));

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, problem.StatusCode);
        Assert.Equal("The cancellation was not confirmed", problem.ProblemDetails.Title);
        Assert.Equal(detail, problem.ProblemDetails.Detail);
    }
}
