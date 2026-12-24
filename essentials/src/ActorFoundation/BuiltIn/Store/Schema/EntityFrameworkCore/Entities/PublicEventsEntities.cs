namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;

/// <summary>The single row with the event settings of the host.</summary>
internal sealed class PublicEventHostEntity
{
    public bool Singleton { get; set; }
    public string ActorType { get; set; } = "";
    public bool ProtectsStarts { get; set; }
}

/// <summary>A published event and how long it is kept.</summary>
internal sealed class EventPublicationEntity
{
    public string Tenant { get; set; } = "";
    public string Key { get; set; } = "";
    public string Operation { get; set; } = "";
    public string Incarnation { get; set; } = "";
    public string Occurrence { get; set; } = "";
    public string EventId { get; set; } = "";
    public string? Payload { get; set; }
    public bool PayloadEscaped { get; set; }
    public long? ReceiptUntil { get; set; }
    public long? KeepUntil { get; set; }
    public long CleanupAt { get; set; }
    public long Ordinal { get; set; }
}

/// <summary>How far delivery of a published event has progressed.</summary>
internal sealed class EventDispatchEntity
{
    public string Occurrence { get; set; } = "";
    public string Ticket { get; set; } = "";
    public string Target { get; set; } = "";
    public int Partition { get; set; }
    public int Status { get; set; }
    public string? LiveThroughInstance { get; set; }
    public string? LiveThroughWait { get; set; }
    public bool LiveComplete { get; set; }
    public string? StartThrough { get; set; }
    public bool StartsComplete { get; set; }
}

/// <summary>A start registration that also takes earlier events.</summary>
internal sealed class EventStartWaitEntity
{
    public string Tenant { get; set; } = "";
    public string Key { get; set; } = "";
    public string Wait { get; set; } = "";
    public string Incarnation { get; set; } = "";
    public string Start { get; set; } = "";
    public long RetainFrom { get; set; }
    public long CatchAfter { get; set; }
    public long CatchThrough { get; set; }
}

/// <summary>One start for one published event.</summary>
internal sealed class EventTargetEntity
{
    public string Tenant { get; set; } = "";
    public string Publication { get; set; } = "";
    public string Registration { get; set; } = "";
    public string Key { get; set; } = "";
    public string Wait { get; set; } = "";
    public string EventId { get; set; } = "";
    public string Start { get; set; } = "";
    public string? Payload { get; set; }
    public bool PayloadEscaped { get; set; }
    public string? Reference { get; set; }
}

/// <summary>A waiting actor that also takes earlier events.</summary>
internal sealed class EventLiveWaitEntity
{
    public string Tenant { get; set; } = "";
    public string Key { get; set; } = "";
    public string Instance { get; set; } = "";
    public string Wait { get; set; } = "";
    public string Registration { get; set; } = "";
    public long RetainFrom { get; set; }
    public long CatchAfter { get; set; }
    public long CatchThrough { get; set; }
}

/// <summary>A delivery of a published event to a waiting actor.</summary>
internal sealed class EventLiveReceiptEntity
{
    public string Occurrence { get; set; } = "";
    public string Delivery { get; set; } = "";
}

/// <summary>Up to which event a tenant's events have been removed.</summary>
internal sealed class EventHorizonEntity
{
    public string Tenant { get; set; } = "";
    public long Through { get; set; }
}

/// <summary>The single row that says which tenant may publish events from a workflow.</summary>
internal sealed class AuthoredEventHostEntity
{
    public bool Singleton { get; set; }
    public string? Tenant { get; set; }
}

/// <summary>An event a workflow published, waiting to be handed over.</summary>
internal sealed class AuthoredEventTransferEntity
{
    public string Occurrence { get; set; } = "";
    public string Publisher { get; set; } = "";
    public int Partition { get; set; }
    public string EventName { get; set; } = "";
    public string? Payload { get; set; }
    public bool PayloadEscaped { get; set; }
    public long CommittedAt { get; set; }
    public string Fingerprint { get; set; } = "";
}
