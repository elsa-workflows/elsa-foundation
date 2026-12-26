using Elsa.Persistence.EntityFramework;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

internal static class RuntimeScheduleOccurrenceEfModule
{
    internal const string SchemaFamily = "RuntimeScheduleOccurrence";
    internal const string RetirementSchemaVersion = "1.1.0";
    internal const string RenewedSchemaVersion = "1.2.0";
    internal const string SchemaVersion = "1.3.0";
    internal const string TableName = "elsa_runtime_schedule_occurrence";

    internal static readonly EfSchemaChain Chain = EfSchemaChain.Of(typeof(RuntimeScheduleOccurrenceEfModule).Assembly, SchemaFamily);
}

[EfSchemaUpcaster("1.0.0", RuntimeScheduleOccurrenceEfModule.RetirementSchemaVersion)]
internal sealed class RuntimeScheduleOccurrenceV1Upcaster : IEfSchemaUpcaster
{
    public RuntimeScheduleOccurrenceV1Upcaster() { }
    public EfSchemaRowContent Upcast(EfSchemaRowContent row) => row;
}

[EfSchemaUpcaster(RuntimeScheduleOccurrenceEfModule.RetirementSchemaVersion, RuntimeScheduleOccurrenceEfModule.RenewedSchemaVersion)]
internal sealed class RuntimeScheduleOccurrenceRetirementUpcaster : IEfSchemaUpcaster
{
    public RuntimeScheduleOccurrenceRetirementUpcaster() { }
    public EfSchemaRowContent Upcast(EfSchemaRowContent row) => row;
}

[EfSchemaUpcaster(RuntimeScheduleOccurrenceEfModule.RenewedSchemaVersion, RuntimeScheduleOccurrenceEfModule.SchemaVersion)]
internal sealed class RuntimeScheduleOccurrenceRenewalUpcaster : IEfSchemaUpcaster
{
    public RuntimeScheduleOccurrenceRenewalUpcaster() { }
    public EfSchemaRowContent Upcast(EfSchemaRowContent row) => row;
}
