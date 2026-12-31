using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.AI.Persistence.EntityFrameworkCore.Services;

/// <summary>The time leases are measured in: the database's own clock, so every host shares one. A test replaces it.</summary>
internal class AssistantStoreClock
{
    public static AssistantStoreClock Instance { get; } = new();

    public virtual Task<DateTimeOffset> NowAsync(DbContext context, CancellationToken cancellationToken) =>
        EfDatabaseClock.NowAsync(context, cancellationToken);
}
