using Elsa.Actors.Durable;
using Xunit;

namespace Elsa.Actors.Tests.Durable;

public sealed class DeadlineClockTests
{
    private const long Now = 1_000_000;
    private static readonly TimeSpan ReadTakes = TimeSpan.FromMilliseconds(300);
    private readonly ManualTime _host = new();
    private readonly DeadlineClock _clock;
    private int _reads;

    public DeadlineClockTests() => _clock = new(_ =>
    {
        _reads++;
        _host.Advance(ReadTakes);
        return ValueTask.FromResult(Now);
    }, _host);

    [Fact]
    public async Task A_deadline_that_is_far_away_needs_no_second_read()
    {
        await _clock.ReadAsync(Now + 60_000, CancellationToken.None);
        _host.Advance(TimeSpan.FromMilliseconds(50));

        var time = await _clock.ReadAsync(Now + 60_000, CancellationToken.None);

        // The database can have read its clock at the end of the query, or at its start.
        Assert.Equal(new(Now + 50, Now + 350), time);
        Assert.Equal(1, _reads);
    }

    [Fact]
    public async Task A_deadline_that_may_have_passed_is_checked_against_the_database()
    {
        await _clock.ReadAsync(Now + 60_000, CancellationToken.None);

        Assert.Equal(new(Now, Now), await _clock.ReadAsync(Now + 300, CancellationToken.None));
        Assert.Equal(2, _reads);
    }

    [Fact]
    public async Task An_old_reading_is_not_used()
    {
        await _clock.ReadAsync(Now + 60_000, CancellationToken.None);
        _host.Advance(TimeSpan.FromSeconds(1));

        await _clock.ReadAsync(Now + 60_000, CancellationToken.None);

        Assert.Equal(2, _reads);
    }

    private sealed class ManualTime : TimeProvider
    {
        private long _elapsed;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _elapsed;
        internal void Advance(TimeSpan time) => _elapsed += time.Ticks;
    }
}
