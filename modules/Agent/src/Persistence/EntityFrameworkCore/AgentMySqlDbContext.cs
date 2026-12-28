using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Agent.Persistence.EntityFrameworkCore;

public sealed class AgentMySqlDbContext(DbContextOptions<AgentMySqlDbContext> options) : AgentDbContext(options)
{
    public const string ExpectedProviderName = EfProviderNames.MySql;
}
