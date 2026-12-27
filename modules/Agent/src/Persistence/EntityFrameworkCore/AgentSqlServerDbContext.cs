using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Agent.Persistence.EntityFrameworkCore;

public sealed class AgentSqlServerDbContext(DbContextOptions<AgentSqlServerDbContext> options) : AgentDbContext(options)
{
    public const string ExpectedProviderName = EfProviderNames.SqlServer;
}
