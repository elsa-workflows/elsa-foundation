using Microsoft.EntityFrameworkCore;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore;

public sealed class PacedCallsSqliteDbContext(DbContextOptions<PacedCallsSqliteDbContext> options) : PacedCallsDbContext(options);
