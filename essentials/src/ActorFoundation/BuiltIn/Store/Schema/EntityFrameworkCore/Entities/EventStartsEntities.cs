namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;

/// <summary>A published workflow whose start waits for events.</summary>
internal sealed class EventStartSlotEntity
{
    public string Tenant { get; set; } = "";
    public string Slot { get; set; } = "";
    public long Revision { get; set; }
    public string Fingerprint { get; set; } = "";
}

/// <summary>One event key that starts a slot.</summary>
internal sealed class EventStartRegistrationEntity
{
    public string Tenant { get; set; } = "";
    public string Slot { get; set; } = "";
    public string Node { get; set; } = "";
    public string Key { get; set; } = "";
    public string Authority { get; set; } = "";
}

/// <summary>One start that an event caused, pending or accepted.</summary>
internal sealed class EventStartTargetEntity
{
    public string Tenant { get; set; } = "";
    public string Id { get; set; } = "";
    public string Slot { get; set; } = "";
    public string Node { get; set; } = "";
    public long Revision { get; set; }
    public string Key { get; set; } = "";
    public string EventId { get; set; } = "";
    public string? Authority { get; set; }
    public string? Payload { get; set; }
    public string? Reference { get; set; }
    public string? Intent { get; set; }
    public string? BirthFingerprint { get; set; }
    public long ReceiptUntil { get; set; }
    public long Ordinal { get; set; }
}

/// <summary>A start registration captured for an event that is delivered in pages.</summary>
internal sealed class PagedEventStartEntity
{
    public string Occurrence { get; set; } = "";
    public string Tenant { get; set; } = "";
    public string Key { get; set; } = "";
    public string Slot { get; set; } = "";
    public string Node { get; set; } = "";
    public long Revision { get; set; }
    public string Authority { get; set; } = "";
}
