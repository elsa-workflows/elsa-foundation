using System.Diagnostics.Metrics;

namespace Elsa.Actors.Tests.Metrics;

/// <summary>Reads the instruments of one meter as an exporter does. A name is followed by the value of its tag, if it has one.</summary>
internal sealed class Readings : IDisposable
{
    private readonly Meter _meter;
    private readonly MeterListener _listener = new();
    private readonly Dictionary<string, double> _values = [];

    internal Readings(Meter meter)
    {
        _meter = meter;
        _listener.InstrumentPublished = (instrument, listener) => { if (instrument.Meter == meter) listener.EnableMeasurementEvents(instrument); };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => _values[Name(instrument, tags)] = value);
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => _values[Name(instrument, tags)] = value);
        _listener.Start();
    }

    internal double this[string name]
    {
        get
        {
            _listener.RecordObservableInstruments();
            return _values[name];
        }
    }

    public void Dispose()
    {
        _listener.Dispose();
        _meter.Dispose();
    }

    private static string Name(Instrument instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
        tags.IsEmpty ? instrument.Name : $"{instrument.Name} {tags[0].Value}";
}
