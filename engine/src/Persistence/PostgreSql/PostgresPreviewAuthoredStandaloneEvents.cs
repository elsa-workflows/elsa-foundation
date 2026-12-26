using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Persistence.PostgreSql;

public static partial class PostgresPreviewHosting
{

    /// <summary>Binds a reader and acknowledgement edge to the installed ordinary publisher scope.</summary>
    public static IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(Func<KernelDb> open, Contract.BoundScope scope)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(scope);
        return new RootAdmission(open, TimeSpan.Zero).BindAuthoredStandaloneEvents(scope);
    }
}
