using System.Text;
using Elsa.Endurance.Checks;
using Elsa.Endurance.Faults;

namespace Elsa.Endurance;

/// <summary>Writes what a run has seen so far. The file is replaced every minute, so a long run can be followed.</summary>
internal sealed class Report(EnduranceSettings settings, OrderChecks checks, FaultInjector faults, ResourceMonitor resources, Findings findings)
{
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken);
            Write("running");
        }
    }

    public void Write(string state)
    {
        var all = findings.All.ToArray();
        var text = new StringBuilder()
            .AppendLine($"# Endurance run: {state}, {all.Length} findings")
            .AppendLine()
            .AppendLine($"{settings.Hosts} hosts, {settings.Rate} orders per second, {DateTimeOffset.UtcNow - _startedAt:d\\.hh\\:mm\\:ss} so far, seed {settings.Seed}, {(settings.SharedDatabase ? "one shared database" : "a separate engine database")}, faults: {settings.Faults}.")
            .AppendLine();

        text.AppendLine("| Scenario | Complete | Refused | Never started | Lost | Repeated effects | Median (s) | 99% (s) | Longest (s) |").AppendLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var (scenario, result) in checks.Results)
        {
            var durations = result.Durations.Order().ToArray();
            string At(double part) => durations.Length == 0 ? "" : $"{durations[(int)((durations.Length - 1) * part)].TotalSeconds:0.0}";
            text.AppendLine($"| {scenario.Name} | {result.Complete} | {result.Refused} | {result.NeverStarted} | {result.Lost} | {result.RepeatedEffects} | {At(0.5)} | {At(0.99)} | {At(1)} |");
        }

        text.AppendLine().AppendLine("## Findings").AppendLine();
        foreach (var kind in all.GroupBy(finding => finding.Kind))
        {
            text.AppendLine($"- **{kind.Key}**: {kind.Count()}");
            foreach (var finding in kind.Take(20)) text.AppendLine($"  - {finding.Subject}: {finding.Text}");
        }

        text.AppendLine().AppendLine("## Faults").AppendLine();
        foreach (var (fault, count) in faults.Counts.OrderBy(fault => fault.Key)) text.AppendLine($"- {fault}: {count}");

        text.AppendLine().AppendLine("## Resources").AppendLine().AppendLine("| Measurement | First | Median | Highest | Last |").AppendLine("|---|---|---|---|---|");
        foreach (var (name, values) in resources.Series.Where(series => series.Value.Max() >= 1))
            text.AppendLine($"| {name} | {values[0]:N0} | {ResourceMonitor.Median(values):N0} | {values.Max():N0} | {values[^1]:N0} |");

        File.WriteAllText(Path.Combine(settings.Output, "report.md"), text.ToString());
    }
}
