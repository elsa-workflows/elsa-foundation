using System.ComponentModel.DataAnnotations;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;

/// <summary>One background job: queued, assigned to a worker for a limited time, or finished with a receipt kept until it expires.</summary>
internal sealed class WorkerAssignmentEntity
{
    [MaxLength(KeyLength.Tenant)] public string Tenant { get; set; } = "";
    public int Partition { get; set; }
    [MaxLength(KeyLength.Actor)] public string Actor { get; set; } = "";
    public long Creation { get; set; }
    public long Generation { get; set; }
    public string JobKey { get; set; } = "";
    public long Deadline { get; set; }
    public int OriginPartition { get; set; }
    [MaxLength(KeyLength.Actor)] public string OriginActor { get; set; } = "";
    public long OriginCreation { get; set; }
    public int? Slot { get; set; }
    public string? Worker { get; set; }
    public string? Attempt { get; set; }
    public long? LeaseUntil { get; set; }
    public int AttemptNumber { get; set; }
    public long? EnteredAt { get; set; }
    public long? ReceiptUntil { get; set; }
    public byte[]? ReceiptResult { get; set; }
    public string? PendingResult { get; set; }
}
