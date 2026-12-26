using System.ComponentModel.DataAnnotations;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;

/// <summary>The single row with the event settings of the host.</summary>
internal sealed class PublicEventHostEntity
{
    public bool Singleton { get; set; }
    public string ActorType { get; set; } = "";
}

/// <summary>A published event and how long it is kept.</summary>
internal sealed class EventPublicationEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.EventKey)] public string Key { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Operation { get; set; } = "";
    [MaxLength(KeyLength.Guid)] public string Incarnation { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Occurrence { get; set; } = "";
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
    [MaxLength(KeyLength.Digest)] public string Occurrence { get; set; } = "";
    [MaxLength(KeyLength.Message)] public string Ticket { get; set; } = "";
    public string Target { get; set; } = "";
    public int Partition { get; set; }
    public int Status { get; set; }
    public string? LiveThroughActor { get; set; }
    public string? LiveThroughWait { get; set; }
    public bool LiveComplete { get; set; }
}

/// <summary>A delivery of a published event to a waiting actor.</summary>
internal sealed class EventLiveReceiptEntity
{
    [MaxLength(KeyLength.Digest)] public string Occurrence { get; set; } = "";
    [MaxLength(KeyLength.Message)] public string Delivery { get; set; } = "";
}

/// <summary>Up to which event a tenant's events have been removed.</summary>
internal sealed class EventHorizonEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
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
    [MaxLength(KeyLength.Digest)] public string Occurrence { get; set; } = "";
    public string Publisher { get; set; } = "";
    public int Partition { get; set; }
    public string EventName { get; set; } = "";
    public string? Payload { get; set; }
    public bool PayloadEscaped { get; set; }
    public long CommittedAt { get; set; }
    public string Fingerprint { get; set; } = "";
}
