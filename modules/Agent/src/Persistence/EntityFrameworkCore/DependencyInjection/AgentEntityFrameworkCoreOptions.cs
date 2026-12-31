namespace Elsa.Agent.Persistence.EntityFrameworkCore.DependencyInjection;

/// <summary>Where the agent sources are stored.</summary>
public sealed class AgentEntityFrameworkCoreOptions
{
    public string Provider { get; set; } = "Sqlite";
    public string? ConnectionString { get; set; }
    public string? ConnectionName { get; set; }
    public string? Schema { get; set; }
    public bool Pooling { get; set; }
}
