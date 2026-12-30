using System.Diagnostics.Metrics;
using Elsa.Actors.Metrics;
using Xunit;

namespace Elsa.Actors.Tests.Metrics;

public sealed class WorkMeterTests
{
    [Fact]
    public void Work_is_active_until_it_ends_and_then_has_a_duration_in_seconds()
    {
        var meter = new Meter(nameof(WorkMeterTests));
        var work = new WorkMeter(meter, "{piece}", "active", "", "duration", "");
        using var readings = new Readings(meter);

        using (work.Begin())
        {
            using (work.Begin()) Assert.Equal(2, readings["active"]);
            Assert.Equal(1, readings["active"]);
        }

        Assert.Equal(0, readings["active"]);
        Assert.InRange(readings["duration"], 0, 60);
    }

    [Fact]
    public void A_listener_that_fails_does_not_fail_the_work()
    {
        using var meter = new Meter(nameof(WorkMeterTests));
        var work = new WorkMeter(meter, "{piece}", "active", "", "duration", "");
        using var listener = new MeterListener { InstrumentPublished = (instrument, sink) => { if (instrument.Meter == meter) sink.EnableMeasurementEvents(instrument); } };
        listener.SetMeasurementEventCallback<double>((_, _, _, _) => throw new InvalidOperationException("The listener failed."));
        listener.Start();

        work.Begin().Dispose();

        Assert.Equal(0, work.Active);
    }

    [Fact]
    public void A_listener_that_fails_on_a_new_instrument_does_not_fail_the_engine()
    {
        using var meter = new Meter(nameof(WorkMeterTests));
        using var listener = new MeterListener { InstrumentPublished = (instrument, _) => { if (instrument.Meter == meter) throw new InvalidOperationException("The listener failed."); } };
        listener.Start();

        var work = new WorkMeter(meter, "{piece}", "active", "", "duration", "");
        work.Begin().Dispose();

        Assert.Equal(0, work.Active);
    }
}
