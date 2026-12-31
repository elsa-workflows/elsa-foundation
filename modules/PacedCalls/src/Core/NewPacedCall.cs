namespace Elsa.PacedCalls.Core;

/// <summary>A call that a workflow hands over.</summary>
/// <param name="Id">The same whenever this activity of this run asks again, so the call is added once.</param>
/// <param name="RunId">The workflow run that waits for the result.</param>
/// <param name="WaitId">The wait in that run which the result resumes.</param>
/// <param name="Request">What to send, as JSON.</param>
public sealed record NewPacedCall(string Id, string RunId, string WaitId, string Request)
{
    /// <summary>For logs, so without the request.</summary>
    public override string ToString() => $"Call {Id} of run {RunId}";
}
