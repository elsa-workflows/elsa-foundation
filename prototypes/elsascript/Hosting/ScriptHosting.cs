using Elsa.Activities;
using ElsaScript.Activities;
using Microsoft.Extensions.DependencyInjection;

namespace ElsaScript.Hosting;

/// <summary>Optional project composition from a trusted package. No command handler or hosting code is needed.</summary>
public interface IScriptModule
{
    void Configure(IServiceCollection services, string storeDirectory);
    IEnumerable<PublishedScript> Publications => [];
}

/// <summary>One trusted, flat source directory. Discovery never changes existing publications.</summary>
public sealed record ScriptMount(string Directory)
{
    public async Task<IReadOnlyDictionary<string, PublishedScript>> DiscoverAsync(ScriptDirectory scripts,
        CancellationToken token = default)
    {
        await scripts.LoadWorkflowsAsync(token);
        return scripts.Discover(Directory);
    }
}

public sealed class ScriptHosting
{
    private readonly IServiceCollection services;
    private ScriptMount? mount;
    private WorkflowExposure? workflows;
    private ActivityExposure activities = new(_ => false);

    internal ScriptHosting(IServiceCollection services) => this.services = services;

    public ScriptHosting AddDirectory(string path)
    {
        if (mount != null) throw new InvalidOperationException("Configure one ElsaScript directory per shell.");
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        mount = new(Path.GetFullPath(path));
        return this;
    }

    public ScriptHosting ExposeActivities(Func<ActivityDescriptor, bool> allows)
    {
        ArgumentNullException.ThrowIfNull(allows);
        activities = new(allows);
        return this;
    }

    public ScriptHosting ExposeWorkflows(string tenant, Func<string, bool> allows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenant);
        ArgumentNullException.ThrowIfNull(allows);
        workflows = new(tenant, allows);
        return this;
    }

    public ScriptHosting AddExtension<T>() where T : class, IScriptExtension
    {
        services.AddSingleton<IScriptExtension, T>();
        return this;
    }

    internal void Register()
    {
        if (mount != null) services.AddSingleton(mount);
        if (workflows != null) services.AddSingleton(workflows);
        services.AddElsaScript(activities);
    }
}

public static class ScriptHostingExtensions
{
    /// <summary>Call once in the Elsa runtime's service collection. Activity and workflow access default to closed.</summary>
    public static IServiceCollection UseElsaScript(this IServiceCollection services, Action<ScriptHosting> configure)
    {
        if (services.Any(x => x.ServiceType == typeof(ScriptDirectory)))
            throw new InvalidOperationException("ElsaScript is already registered in this shell.");
        var host = new ScriptHosting(services);
        configure(host);
        host.Register();
        return services;
    }
}
