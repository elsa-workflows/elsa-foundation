using Elsa.Cluster.EntityFrameworkCore;
using Elsa.Cluster.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Specifications.PackageManifest.Generator.Hints;

// Exercise the provider's canonical report comparison through its real bounded store write.
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Elsa.Cluster.EntityFrameworkCore.Tests")]

// The single, discoverable declaration of this module. EfModuleCatalog.Discover reads this, so the
// persistence tool finds the membership table in any host closure that carries this assembly, and EfModuleBinding.For
// derives the registration's binding from it.
[assembly: EfModule(
    "Cluster.Membership",
    typeof(ClusterMembershipDbContext),
    HistoryModule = ClusterMembershipEfModule.HistoryModuleName,
    Sqlite = typeof(ClusterMembershipSqliteDbContext),
    SqlServer = typeof(ClusterMembershipSqlServerDbContext),
    PostgreSql = typeof(ClusterMembershipPostgreSqlDbContext),
    MySql = typeof(ClusterMembershipMySqlDbContext),
    DisplayName = "Cluster membership")]

// Mirrors the [EfModule] name above into elsa-package.json's extensions.efModules; EfModuleDescriptorTests guards that
// the two never drift apart.
[assembly: ManifestExtension("efModules", ClusterMembershipEfModule.Name)]

// The schema family this module owns, at the version its rows are stamped and read with. A host's
// readability report is derived from it alone; every SchemaFamily constant must be declared here, at
// the version its rows use; that holds by review until #2606 restores a compiled check.
[assembly: EfSchemaFamily(ClusterMembershipEfModule.SchemaFamily, ClusterMembershipEfModule.Name, ClusterMembershipEfModule.SchemaVersion)]

// Content and integrity columns: see foundation/Persistence/src/EntityFrameworkCore/EXTENSION_POINTS.md, "Content and integrity columns".
[assembly: EfSchemaContent(ClusterMembershipEfModule.SchemaFamily, typeof(ClusterMemberEntity), nameof(ClusterMemberEntity.ReportJson))]
