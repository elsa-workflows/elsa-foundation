using Microsoft.EntityFrameworkCore;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore;

public sealed class PacedCallsSqlServerDbContext(DbContextOptions<PacedCallsSqlServerDbContext> options) : PacedCallsDbContext(options);
