using Elsa.Agent.Core.Sources;
using Elsa.Tasks.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Agent.Persistence.EntityFrameworkCore.DependencyInjection;

/// <summary>Stops a host that registered another source backend beside the selected one.</summary>
internal sealed class AgentSourceRegistrationStartupTask(IServiceCollection services, ServiceDescriptor reader, ServiceDescriptor writer) : IStartupTask
{
    public Task ExecuteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var readers = services.Where(x => x.ServiceType == typeof(IAgentSourceReader)).ToArray();
        var writers = services.Where(x => x.ServiceType == typeof(IAgentSourceWriter)).ToArray();
        if (readers.Length != 1 || writers.Length != 1 || !ReferenceEquals(readers[0], reader) || !ReferenceEquals(writers[0], writer))
            throw new InvalidOperationException("Agent source persistence requires exactly one selected reader/writer backend; registrations changed outside its selection boundary.");
        return Task.CompletedTask;
    }
}
