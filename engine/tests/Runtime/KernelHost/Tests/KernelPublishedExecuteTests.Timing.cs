using System.Diagnostics;
using Xunit.Abstractions;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed partial class KernelPublishedExecuteTests
{
    private sealed class ExecuteTiming(ITestOutputHelper output)
    {
        private const int MaxCheckpoints = 64;
        private readonly List<(string Phase, TimeSpan Elapsed)> _checkpoints = new(MaxCheckpoints);
        private TimeSpan _budget;
        private long _started;
        private string _phase = "budget-start";
        private (TimeSpan Elapsed, bool Cancelled)? _failure;

        internal bool HasFailed => _failure.HasValue;

        internal void Start(TimeSpan budget)
        {
            _budget = budget;
            _started = Stopwatch.GetTimestamp();
            Mark("budget-start");
        }

        internal void Mark(string phase)
        {
            _phase = phase;
            if (_checkpoints.Count < MaxCheckpoints)
                _checkpoints.Add((phase, Stopwatch.GetElapsedTime(_started)));
        }

        internal void CaptureFailure(CancellationToken deadline) =>
            _failure ??= (Stopwatch.GetElapsedTime(_started), deadline.IsCancellationRequested);

        internal void WriteFailure()
        {
            if (_failure is not { } failure) return;
            try
            {
                var remaining = Math.Max(0, (_budget - failure.Elapsed).TotalSeconds);
                output.WriteLine(FormattableString.Invariant(
                    $"Published Execute timing: budget={_budget.TotalSeconds:F3}s elapsed={failure.Elapsed.TotalSeconds:F3}s remaining={remaining:F3}s shared-deadline-cancelled={failure.Cancelled} phase={_phase}"));
                foreach (var (phase, elapsed) in _checkpoints)
                    output.WriteLine(FormattableString.Invariant($"  +{elapsed.TotalSeconds:F3}s {phase}"));
            }
            catch
            {
                // A reporting failure must not replace the original test exception.
            }
        }
    }
}
