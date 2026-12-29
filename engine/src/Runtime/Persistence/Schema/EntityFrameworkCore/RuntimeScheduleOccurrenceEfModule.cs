using Elsa.Persistence.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

internal static class RuntimeScheduleOccurrenceEfModule
{
    internal const string SchemaFamily = "RuntimeScheduleOccurrence";
    internal const string SchemaVersion = "1.0.0";
    internal const string TableName = "elsa_runtime_schedule_occurrence";

    internal static readonly EfSchemaChain Chain = EfSchemaChain.Of(typeof(RuntimeScheduleOccurrenceEfModule).Assembly, SchemaFamily);
}
