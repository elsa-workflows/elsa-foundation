namespace Elsa.Weaver.Core.Context;

/// <summary>A module-owned resource identity. The module interprets its revision and collection targets.</summary>
public sealed record WeaverResourceTarget(string ModuleId, string ResourceType, string? ResourceId, string? Revision)
{
    public string? DisplayName { get; init; }
    public string? Route { get; init; }
}
