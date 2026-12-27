using Elsa.Persistence.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

internal static class RuntimeAuthoredEventCohortEfModule
{
    internal const string SchemaFamily = "RuntimeAuthoredEventCohort";
    internal const string SchemaVersion = "1.0.0";

    internal static readonly EfSchemaChain Chain = EfSchemaChain.Of(typeof(RuntimeAuthoredEventCohortEfModule).Assembly, SchemaFamily);
}
