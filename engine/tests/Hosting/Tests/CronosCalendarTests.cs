using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Engine.Model;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Cron occurrences on Cronos.</summary>
public sealed class CronosCalendarTests
{
    [Fact]
    public void Five_fields_are_standard_cron_and_an_occurrence_is_strictly_after()
    {
        var calendar = new CronosCalendar();
        var midnight = new DateTimeOffset(2026, 11, 25, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        Assert.Equal(midnight + 60_000, calendar.Next("* * * * *", midnight));
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 9, 30, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), calendar.Next("30 9 * * *", midnight + 10 * 3_600_000));
    }

    [Fact]
    public void Six_fields_include_seconds()
    {
        var midnight = new DateTimeOffset(2026, 11, 25, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        Assert.Equal(midnight + 30_000, new CronosCalendar().Next("*/30 * * * * *", midnight));
    }

    [Fact]
    public void An_expression_that_does_not_read_is_refused()
    {
        Assert.NotNull(CronosCalendar.Error("* * *"));
        Assert.Null(CronosCalendar.Error("0 0 * * *"));
        Assert.Throws<FormatException>(() => new CronosCalendar().Next("not cron", 0));
    }
}
