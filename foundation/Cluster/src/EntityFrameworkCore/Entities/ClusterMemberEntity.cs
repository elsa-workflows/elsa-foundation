namespace Elsa.Cluster.EntityFrameworkCore.Entities;

/// <summary>
/// One member of the fleet: one incarnation of one host id. A member writes only its own row, except
/// that a joining member marks the current incarnation of its host id displaced, and cleanup deletes rows. Every write is
/// a compare-and-set on <see cref="Revision"/>.
/// </summary>
internal sealed class ClusterMemberEntity
{
    public string HostId { get; set; } = null!;

    public string Incarnation { get; set; } = null!;

    /// <summary>
    /// Equal to <see cref="HostId"/> while this row is its host id's current incarnation, and <see langword="null"/> once
    /// a later incarnation has displaced it. A unique index over it makes "at most one current incarnation per host id" a
    /// fact the database enforces, so two joins racing for one host id cannot both succeed.
    /// </summary>
    public string? CurrentHostId { get; set; }

    /// <summary>The member's status by name: joining, active, draining or left. It only moves forward.</summary>
    public string Status { get; set; } = null!;

    /// <summary>
    /// The member's clock at the start of its last successful heartbeat, which is also the instant it measures its own
    /// lapse from. Ticks, so every engine stores and compares it exactly.
    /// </summary>
    public long HeartbeatAtUtcTicks { get; set; }

    /// <summary>The entry's own expiry period, which readers judge it by.</summary>
    public long ExpiryPeriodTicks { get; set; }

    /// <summary>When the member left, on its own clock; what cleanup measures a departed entry from.</summary>
    public long? LeftAtUtcTicks { get; set; }

    /// <summary>The member's latest published report.</summary>
    public string ReportJson { get; set; } = null!;

    /// <summary>Rises each time the member publishes a report that differs from its previous one.</summary>
    public long ReportRevision { get; set; }

    /// <summary>The compare-and-set token of every write. It only moves forward while the row exists.</summary>
    public long Revision { get; set; }

    /// <summary>The persisted-schema version of this row: <see cref="ClusterMembershipEfModule.SchemaVersion"/>.</summary>
    public string SchemaVersion { get; set; } = null!;
}
