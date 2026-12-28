using Elsa.Persistence.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

internal static class RuntimeScheduleControlEfModule
{
    internal const string SchemaFamily = "RuntimeScheduleControl";
    internal const string SchemaVersion = "1.0.0";
    internal const string TableName = "elsa_runtime_schedule_control";
    internal const string CutoverTableName = "elsa_runtime_schedule_cutover";

    internal static readonly EfSchemaChain Chain = EfSchemaChain.Of(typeof(RuntimeScheduleControlEfModule).Assembly, SchemaFamily);
}
