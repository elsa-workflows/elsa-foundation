using System.Diagnostics.Metrics;
using Elsa.PacedCalls.Core;
using Xunit;

namespace Elsa.PacedCalls.Tests;

public sealed class BacklogMetricsTests
{
    [Fact]
    public void The_shells_of_a_process_share_their_instruments_and_a_stopped_shell_disappears()
    {
        var instruments = new List<Instrument>();
        var waiting = new Dictionary<string, double>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, self) =>
        {
            if (instrument.Name != "elsa.paced_calls.waiting") return;
            instruments.Add(instrument);
            self.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((_, value, tags, _) => waiting[(string)tags[0].Value!] = value);
        listener.Start();

        using var first = new BacklogMetrics();
        first.Show([Waiting("shared", 100), Waiting("own", 5)]);
        var second = new BacklogMetrics();
        second.Show([Waiting("shared", 1)]);
        Assert.Equal((100, 5), Read());

        first.Dispose();
        Assert.Equal((1, null), Read());
        second.Dispose();
        Assert.Equal((null, null), Read());
        Assert.Single(instruments);

        (double?, double?) Read()
        {
            waiting.Clear();
            listener.RecordObservableInstruments();
            return (Value("shared"), Value("own"));
        }

        double? Value(string endpoint) => waiting.TryGetValue(endpoint, out var value) ? value : null;
    }

    private static EndpointBacklog Waiting(string endpoint, int count) => new(endpoint, null, null, count, 0, null);
}
