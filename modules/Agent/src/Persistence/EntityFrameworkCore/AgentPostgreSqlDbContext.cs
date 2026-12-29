using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Agent.Persistence.EntityFrameworkCore;

public sealed class AgentPostgreSqlDbContext(DbContextOptions<AgentPostgreSqlDbContext> options) : AgentDbContext(options)
{
    public const string ExpectedProviderName = EfProviderNames.PostgreSql;
}
