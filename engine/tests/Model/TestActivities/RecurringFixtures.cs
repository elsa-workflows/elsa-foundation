using System.Text.Json.Nodes;

namespace Elsa.Workflows.Engine.Model;

/// <summary>
/// How a Timer's interval reads, as on the old core: text that starts with <c>P</c> is an ISO 8601 duration (<c>PT5M</c>),
/// anything else a time span (<c>00:05:00</c>, or <c>1</c> for a day); at least <see cref="MinInterval"/>. The schedule actor
/// reads it with the same rule (its <c>RecurringSchedule.TryParseInterval</c>; layer 3 shares no project between the two).
/// </summary>
internal static class ScheduleIntervals
{
    /// <summary>The shortest interval: one second.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(1);

    public static bool TryParse(string? text, out TimeSpan interval)
    {
        interval = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        if (text.StartsWith('P'))
        {
            try { interval = System.Xml.XmlConvert.ToTimeSpan(text); }
            catch (Exception refused) when (refused is FormatException or OverflowException) { return false; }
        }
        else if (!TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out interval)) return false;
        return interval >= MinInterval;
    }
}

internal sealed record TimerResult(string Interval);

/// <summary>
/// The old core's Timer: a recurring start trigger that starts a new run every <see cref="Interval"/>, counted from each
/// occurrence. The host's schedule actor fires it; the run completes it at once with its interval. A definition with one
/// away from where a run begins is refused, as on the old core (NativeSchedules).
/// </summary>
internal sealed class Timer : StatefulActivity<TimerResult, Unit, JsonNode?>
{
    [Input] public string Interval { get; set; } = "";
    /// <summary>Whether the result has the designer's shape, <c>{ interval }</c> (spec 1257). The mapper sets it for every published node.</summary>
    [Input] public bool DesignerResult { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(StartContext<JsonNode?> context) => new(Completed());
    protected override ValueTask<Transition> ResumeAsync(ResumeContext<Unit, JsonNode?> context) => new(Completed());

    private Transition Completed() => DesignerResult ? DesignerResults.Complete(DesignerResults.Timer(Interval)) : Complete(new TimerResult(Interval));
}

internal sealed record CronResult(string Expression);

/// <summary>
/// The old core's Cron: a recurring start trigger that starts a new run at each occurrence of its <see cref="Expression"/>,
/// in UTC. The host's schedule actor fires it; the run completes it at once with its expression. A definition with one away
/// from where a run begins is refused, as on the old core (NativeSchedules).
/// </summary>
internal sealed class Cron : StatefulActivity<CronResult, Unit, JsonNode?>
{
    [Input] public string Expression { get; set; } = "";
    /// <summary>Whether the result has the designer's shape, <c>{ expression }</c> (spec 1257). The mapper sets it for every published node.</summary>
    [Input] public bool DesignerResult { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(StartContext<JsonNode?> context) => new(Completed());
    protected override ValueTask<Transition> ResumeAsync(ResumeContext<Unit, JsonNode?> context) => new(Completed());

    private Transition Completed() => DesignerResult ? DesignerResults.Complete(DesignerResults.Cron(Expression)) : Complete(new CronResult(Expression));
}

internal static partial class TestWf
{
    public static Node Timer(string id, string interval) => Node<Timer>(id, ("Interval", interval));
    public static Node Cron(string id, string expression) => Node<Cron>(id, ("Expression", expression));
}
