using System.ComponentModel.DataAnnotations;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;

/// <summary>An operator command, kept to recognise a duplicate.</summary>
internal sealed class OperatorReceiptEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Operation { get; set; } = "";
    public string Reference { get; set; } = "";
    public long Until { get; set; }
}

/// <summary>An event that a parked actor did not take.</summary>
internal sealed class ParkSkippedEventEntity
{
    [MaxLength(KeyLength.Digest)] public string Reference { get; set; } = "";
    [MaxLength(KeyLength.EventKey)] public string Key { get; set; } = "";
    [MaxLength(KeyLength.Name)] public string Wait { get; set; } = "";
    [MaxLength(KeyLength.Digest)] public string Event { get; set; } = "";
}

/// <summary>A timed job message that must survive while its actor is parked.</summary>
internal sealed class ProtectedTimedJobEntity
{
    [MaxLength(KeyLength.Message)] public string Id { get; set; } = "";
    public long InboxScope { get; set; }
    [MaxLength(KeyLength.Actor)] public string Actor { get; set; } = "";
}

/// <summary>How long a tenant keeps ended actors.</summary>
internal sealed class RetentionPolicyEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    public string ActorType { get; set; } = "";
    public long Revision { get; set; }
    public long? FinishedTicks { get; set; }
    public long? CancelledTicks { get; set; }
    public long? FaultedTicks { get; set; }
    public byte[] Authentication { get; set; } = [];
}
