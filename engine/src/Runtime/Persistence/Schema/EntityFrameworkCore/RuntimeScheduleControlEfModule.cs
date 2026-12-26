using Elsa.Persistence.EntityFramework;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

internal static class RuntimeScheduleControlEfModule
{
    internal const string SchemaFamily = "RuntimeScheduleControl";
    internal const string InitialSchemaVersion = "1.0.0";
    internal const string SchemaVersion = "1.1.0";
    internal const string TableName = "elsa_runtime_schedule_control";
    internal const string CutoverTableName = "elsa_runtime_schedule_cutover";

    internal static readonly EfSchemaChain Chain = EfSchemaChain.Of(typeof(RuntimeScheduleControlEfModule).Assembly, SchemaFamily);
}

[EfSchemaUpcaster(RuntimeScheduleControlEfModule.InitialSchemaVersion, RuntimeScheduleControlEfModule.SchemaVersion)]
internal sealed class RuntimeScheduleControlV1Upcaster : IEfSchemaUpcaster
{
    public RuntimeScheduleControlV1Upcaster() { }
    public EfSchemaRowContent Upcast(EfSchemaRowContent row) => row;
}
