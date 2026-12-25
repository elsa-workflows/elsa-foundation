using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;

namespace Elsa.Activities.Primitives.Activities;

internal sealed class EventTriggerIndex(RuntimeTriggerCapabilities? capabilities = null) : ITriggerIndex
{
    internal const string Namespace = "event";
    private const string Prefix = Namespace + ":";

    internal const string CorrelationNamespace = "event-correlation";

    /// <summary>The kernel's key for a start by a correlated publish. Reserved here, so that no module can claim it.</summary>
    internal const string CorrelatedStartNamespace = "event-start";

    internal static string Key(string name) => Prefix + name;

    internal static string Key(string name, string correlationId) =>
        CorrelationNamespace + ":" + Convert.ToHexStringLower(SHA256.HashData(
            Encoding.UTF8.GetBytes(FormattableString.Invariant($"{name.Length}:{name}{correlationId}"))));

    internal static string? NormalizeCorrelation(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public string KeyPrefix => Namespace;
    public IReadOnlySet<string> ActivityTypes { get; } = new HashSet<string>(StringComparer.Ordinal) { Event.ActivityType };

    public TriggerCheck Check(IReadOnlyList<ServedTrigger> candidates, IReadOnlyList<ServedTrigger> served)
    {
        var starts = new Dictionary<string, TriggerStart>(StringComparer.Ordinal);
        var refusals = new List<ActivityFault>();
        foreach (var trigger in candidates.Where(candidate => candidate.StartsRun))
        {
            if (trigger.LiteralInputs.TryGetValue(nameof(Event.CanStartWorkflow), out var canStart))
            {
                if (canStart.ValueKind == JsonValueKind.False) continue;
                if (canStart.ValueKind is not (JsonValueKind.True or JsonValueKind.Null))
                {
                    refusals.Add(StartPermissionRefusal(trigger.ActivityId));
                    continue;
                }
            }
            else if (trigger.BoundInputs.Contains(nameof(Event.CanStartWorkflow)))
            {
                refusals.Add(StartPermissionRefusal(trigger.ActivityId));
                continue;
            }

            if (capabilities?.StoredPublishStarts != true)
            {
                refusals.Add(new("event.start.storage-unavailable", "This host does not support stored Event starts. An Event used as a wait can still run."));
                continue;
            }

            var literal = trigger.LiteralInputs.GetValueOrDefault(nameof(Event.EventName));
            var name = literal.ValueKind == JsonValueKind.String ? literal.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || name.Contains('\0') ||
                Encoding.UTF8.GetByteCount(name) + Prefix.Length > 1024 ||
                Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(name)) != name)
            {
                refusals.Add(new("event.start.invalid-name",
                    $"Event start node '{trigger.ActivityId}' requires a literal Event name supported by the installed store."));
                continue;
            }
            starts.Add(trigger.ActivityId, new(Key(name), TriggerReach.Publish));
        }
        return new(starts, refusals);
    }

    private static ActivityFault StartPermissionRefusal(string nodeId) =>
        new("event.start.invalid-permission", $"Event start node '{nodeId}' requires a literal Can start workflow setting.");

    // The existing durable Event relay still applies the stored generations, including historical adoption.
    public ValueTask ApplyAsync(IReadOnlyList<ServedTrigger> triggers, long generation, CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;
}
