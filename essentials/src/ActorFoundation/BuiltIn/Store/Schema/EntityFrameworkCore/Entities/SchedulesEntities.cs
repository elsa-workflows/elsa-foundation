namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;

/// <summary>The single row that names the actor owning all schedules.</summary>
internal sealed class ScheduleOwnerModeEntity
{
    public int Singleton { get; set; }
    public string? ScheduleActor { get; set; }
    public string? WorkerTenant { get; set; }
}

/// <summary>The actor that runs one schedule.</summary>
internal sealed class ScheduleRootEntity
{
    public string Tenant { get; set; } = "";
    public string Key { get; set; } = "";
    public string Definition { get; set; } = "";
    public string Reference { get; set; } = "";
    public string ActorType { get; set; } = "";
}

/// <summary>The latest accepted definition of one schedule.</summary>
internal sealed class ScheduleControlEntity
{
    public string Tenant { get; set; } = "";
    public string Key { get; set; } = "";
    public string Definition { get; set; } = "";
    public string ActorType { get; set; } = "";
    public long Revision { get; set; }
    public string Kind { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string? Reference { get; set; }
}

/// <summary>Which schedule actor a started actor came from.</summary>
internal sealed class ScheduleLineageEntity
{
    public string Tenant { get; set; } = "";
    public string Reference { get; set; } = "";
    public string RootReference { get; set; } = "";
    public bool Retired { get; set; }
}
