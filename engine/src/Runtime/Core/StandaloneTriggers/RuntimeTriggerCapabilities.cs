namespace Elsa.Workflows.Runtime.Core.StandaloneTriggers;

/// <summary>Capabilities of the selected workflow runtime provider, available when composing trigger indexes.</summary>
public sealed class RuntimeTriggerCapabilities(bool storedPublishStarts)
{
    /// <summary>Whether this provider can persist and serve publication-triggered starts.</summary>
    public bool StoredPublishStarts { get; } = storedPublishStarts;

    /// <summary>Whether this host serves module request starts and whether its provider takes live request waits.</summary>
    public bool ServedRequestStarts { get; init; }
    public bool ServedRequestWaits { get; init; }
}
