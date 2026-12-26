using System.Diagnostics.Metrics;

namespace Elsa.Workflows.Engine.Simulation;

internal sealed class EventTicketMeasurements : IDisposable
{
    private readonly MeterListener _listener = new();

    internal EventTicketMeasurements(string kind)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "Elsa.Workflows.Engine" && instrument.Name == "elsa.engine.events.ticket_failures")
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>((_, count, tags, _) =>
        {
            foreach (var tag in tags)
                if (tag.Key == "kind" && Equals(tag.Value, kind)) Failures += count;
        });
        _listener.Start();
    }

    internal long Failures { get; private set; }
    public void Dispose() => _listener.Dispose();
}
