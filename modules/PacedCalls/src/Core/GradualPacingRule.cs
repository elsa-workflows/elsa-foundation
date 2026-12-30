namespace Elsa.PacedCalls.Core;

/// <summary>
/// Closes the gate after a few failures in a row and then sends one test call at a time, with a growing wait in between.
/// The first answer opens the gate for one call, and every answer after it allows one more, so a recovering endpoint
/// isn't flooded with everything that waited.
/// </summary>
internal sealed class GradualPacingRule : IPacingRule
{
    public EndpointGate? TryStart(EndpointGate gate, int callsUnderWay, PacedEndpoint endpoint, DateTimeOffset now)
    {
        var limit = gate.IsClosed ? 1 : Math.Min(gate.ParallelCalls, endpoint.MaxParallelCalls);
        return now < gate.NextStartAt || callsUnderWay >= limit ? null : gate with { NextStartAt = now + endpoint.MinInterval };
    }

    public EndpointGate Settle(EndpointGate gate, CallResult result, bool isTest, PacedEndpoint endpoint, DateTimeOffset now)
    {
        return (gate.IsClosed, isTest, result.IsAnswer) switch
        {
            // The call left before the gate closed, so it says nothing about the endpoint as it is now.
            (true, false, _) => gate,
            (true, true, true) => gate with { ClosedAt = null, FailedTests = 0, FailuresInARow = 0, ParallelCalls = 1 },
            (true, true, false) => gate with
            {
                FailedTests = gate.FailedTests + 1, NextStartAt = NextTest(gate.FailedTests + 1)
            },
            (false, _, true) => gate with
            {
                FailuresInARow = 0, ParallelCalls = Math.Min(gate.ParallelCalls + 1, endpoint.MaxParallelCalls)
            },
            (false, _, false) when gate.FailuresInARow + 1 < endpoint.FailuresBeforeClosing =>
                gate with { FailuresInARow = gate.FailuresInARow + 1 },
            (false, _, false) => gate with
            {
                FailuresInARow = gate.FailuresInARow + 1, ClosedAt = now, NextStartAt = NextTest(0)
            }
        };

        // The minimum interval holds for test calls too.
        DateTimeOffset NextTest(int failedTests)
        {
            var next = now + endpoint.TestDelay.Delay(failedTests);
            return next > gate.NextStartAt ? next : gate.NextStartAt;
        }
    }
}
