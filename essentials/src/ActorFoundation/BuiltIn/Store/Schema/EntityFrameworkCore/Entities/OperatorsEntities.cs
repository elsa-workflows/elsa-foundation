namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;

/// <summary>An operator command, kept to recognise a duplicate.</summary>
public sealed class OperatorReceiptEntity
{
    public string Tenant { get; set; } = "";
    public string Operation { get; set; } = "";
    public string Reference { get; set; } = "";
    public long Until { get; set; }
}

/// <summary>An event that a parked actor did not take.</summary>
public sealed class ParkSkippedEventEntity
{
    public string Reference { get; set; } = "";
    public string Key { get; set; } = "";
    public string Wait { get; set; } = "";
    public string Event { get; set; } = "";
}

/// <summary>A timed job message that must survive while its actor is parked.</summary>
public sealed class ProtectedTimedJobEntity
{
    public string Id { get; set; } = "";
    public long InboxScope { get; set; }
    public string Actor { get; set; } = "";
}

/// <summary>How long a tenant keeps ended actors.</summary>
public sealed class RetentionPolicyEntity
{
    public string Tenant { get; set; } = "";
    public string ActorType { get; set; } = "";
    public long Revision { get; set; }
    public long? FinishedTicks { get; set; }
    public long? CancelledTicks { get; set; }
    public long? FaultedTicks { get; set; }
    public byte[] Authentication { get; set; } = [];
}
