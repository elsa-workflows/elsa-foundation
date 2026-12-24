using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Foundation.Postgres;

public static partial class PostgresPreviewHosting
{

    /// <summary>Binds a reader and acknowledgement edge to the installed ordinary publisher scope.</summary>
    public static IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(Func<KernelDb> open, Contract.BoundScope scope)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(scope);
        return new PostgresRootAdmission(open, TimeSpan.Zero).BindAuthoredStandaloneEvents(scope);
    }
}
