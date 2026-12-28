using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Agent.Persistence.EntityFrameworkCore;

public sealed class AgentSqliteDbContext(DbContextOptions<AgentSqliteDbContext> options) : AgentDbContext(options)
{
    public const string ExpectedProviderName = EfProviderNames.Sqlite;
}
