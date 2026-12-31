using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Contract = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>Gives a check the job workers that every host has, for the actors under test.</summary>
internal static class CheckJobWorkers
{
    internal static SqliteEmbeddedHostedService WithJobs(this SqliteEmbeddedHostedService host, string tenant, params Contract.IActorType[] actors)
    {
        host.JobWorkers = RoutedJob.For(tenant, actors);
        return host;
    }

    internal static ServerHostedService WithJobs(this ServerHostedService host, string tenant, params Contract.IActorType[] actors)
    {
        host.JobWorkers = RoutedJob.For(tenant, actors);
        return host;
    }
}
