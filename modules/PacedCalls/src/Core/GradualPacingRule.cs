namespace Elsa.PacedCalls.Core;

/// <summary>
/// Closes the gate after a few failures in a row and then tests it with one call or health check at a time, with a growing wait in between.
/// The first answer opens the gate for one call, and every answer after it allows one more, so a recovering endpoint
/// isn't flooded with everything that waited.
/// </summary>
internal sealed class GradualPacingRule : IPacingRule
{
    public EndpointGate? TryStart(EndpointGate gate, int callsUnderWay, PacedEndpoint endpoint, DateTimeOffset now)
    {
        if (gate.IsClosed && endpoint.HasHealthCheck) return null;
        var limit = gate.IsClosed ? 1 : Math.Min(gate.ParallelCalls, endpoint.MaxParallelCalls);
        return now < gate.NextStartAt || callsUnderWay >= limit ? null : gate with { NextStartAt = now + endpoint.MinInterval };
    }

    public EndpointGate Settle(EndpointGate gate, CallResult result, bool isTest, PacedEndpoint endpoint, DateTimeOffset now)
    {
        // Nothing was sent, so a closed gate tests with the next call.
        if (result.Kind == CallResultKind.Invalid) return gate;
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
                FailuresInARow = 0, FailedTests = 0, ParallelCalls = Math.Min(gate.ParallelCalls + 1, endpoint.MaxParallelCalls)
            },
            (false, _, false) when gate.FailuresInARow + 1 < endpoint.FailuresBeforeClosing =>
                gate with { FailuresInARow = gate.FailuresInARow + 1 },
            (false, _, false) => gate with
            {
                FailuresInARow = gate.FailuresInARow + 1, ClosedAt = now, NextStartAt = NextTest(gate.FailedTests)
            }
        };

        // The minimum interval holds for test calls too.
        DateTimeOffset NextTest(int failedTests)
        {
            var next = now + endpoint.TestDelay.Delay(failedTests);
            return next > gate.NextStartAt ? next : gate.NextStartAt;
        }
    }

    // A call from before the gate closed could close it again right after a good check, so the check waits for those calls.
    public EndpointGate? TryStartHealthCheck(EndpointGate gate, int callsUnderWay, PacedEndpoint endpoint, DateTimeOffset now) =>
        gate.IsClosed && callsUnderWay == 0 && now >= gate.NextStartAt
            ? gate with { NextStartAt = now + endpoint.CallTimeout + PacedCall.SettleTime }
            : null;

    public EndpointGate SettleHealthCheck(EndpointGate gate, bool isUp, PacedEndpoint endpoint, DateTimeOffset now)
    {
        // A good check is no proof that calls work. Until a call is answered it counts as a failed test too, so the first
        // failed call closes the gate again, for longer than before.
        var checkedGate = gate with { FailedTests = gate.FailedTests + 1 };
        return isUp
            ? checkedGate with { ClosedAt = null, FailuresInARow = endpoint.FailuresBeforeClosing - 1, ParallelCalls = 1, NextStartAt = now }
            : checkedGate with { NextStartAt = now + endpoint.TestDelay.Delay(checkedGate.FailedTests) };
    }
}
