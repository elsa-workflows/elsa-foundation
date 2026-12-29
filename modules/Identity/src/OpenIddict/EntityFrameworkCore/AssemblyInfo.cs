using Elsa.Foundation.Identity.OpenIddict.EntityFrameworkCore;
using Elsa.Foundation.Identity.OpenIddict.EntityFrameworkCore.Engines;
using Elsa.Persistence.EntityFrameworkCore;

// The persistence tool finds the store through this and migrates it with the host's other modules. It has no MySQL context
// (OpenIddictStoreEngines says why), and no schema family, because its rows are OpenIddict's own.
[assembly: EfModule(
    "Identity.OpenIddict",
    typeof(OpenIddictIdentityDbContext),
    HistoryModule = OpenIddictStoreEngines.Module,
    Sqlite = typeof(OpenIddictIdentityDbContext),
    SqlServer = typeof(OpenIddictIdentitySqlServerDbContext),
    PostgreSql = typeof(OpenIddictIdentityPostgreSqlDbContext),
    DisplayName = OpenIddictStoreEngines.Owner,
    DefaultSqliteConnectionString = OpenIddictEntityFrameworkCoreDefaults.DefaultConnectionString,
    FixedSchema = OpenIddictIdentityDbContext.Schema)]
