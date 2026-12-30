using Elsa.Actors.Addressing;

namespace Elsa.Actors.Durable;

internal sealed class JobContext(InstanceRef instance, string key, string? arguments, long creation, int attemptNumber, long? deadline) : IJob
{
    internal string? FoundationInlineTenant { get; init; }
    internal FoundationDispatchHeader? FoundationRoot { get; init; }
    internal string? QualifiedAttemptId { get; init; }
    public InstanceRef Instance { get; } = instance;
    public string Key { get; } = key;
    public string? Arguments { get; } = arguments;
    public long Creation { get; } = creation;
    public int AttemptNumber { get; } = attemptNumber;
    public int FailedAttempts { get; init; }
    public long? Deadline { get; } = deadline;

    private string? _attemptId;
    public string AttemptId => QualifiedAttemptId ??
        LazyInitializer.EnsureInitialized(ref _attemptId, static () => Guid.NewGuid().ToString("N"));
}
