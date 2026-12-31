using Elsa.Workflows.Engine.Core.WorkloadClasses;

namespace Elsa.Workflows.Engine.Hosting.WorkloadClasses;

/// <summary>Classifies a start by the workflows and sources that the host's settings give each class.</summary>
internal sealed class ConfiguredWorkloadClassifier(IDictionary<string, WorkloadClassSettings> classes) : IWorkloadClassifier
{
    private readonly Dictionary<string, string> _byWorkflow = Index(classes, settings => settings.Workflows, nameof(WorkloadClassSettings.Workflows), StringComparer.Ordinal);
    private readonly Dictionary<string, string> _bySource = Index(classes, settings => settings.Sources, nameof(WorkloadClassSettings.Sources), StringComparer.OrdinalIgnoreCase);

    public string? Classify(WorkloadStart start) => _byWorkflow.GetValueOrDefault(start.DefinitionId) ??
        (start.TriggerType is { } trigger ? _bySource.GetValueOrDefault(trigger) : null);

    private static Dictionary<string, string> Index(IDictionary<string, WorkloadClassSettings> classes, Func<WorkloadClassSettings, string[]?> select,
        string setting, StringComparer comparer)
    {
        var index = new Dictionary<string, string>(comparer);
        foreach (var (name, settings) in classes)
            foreach (var item in select(settings) ?? [])
                if (!index.TryAdd(item, name) && index[item] != name)
                    throw new InvalidOperationException($"'{item}' is in the {setting} of the workload classes '{index[item]}' and '{name}'. Give it one class.");
        return index;
    }
}
