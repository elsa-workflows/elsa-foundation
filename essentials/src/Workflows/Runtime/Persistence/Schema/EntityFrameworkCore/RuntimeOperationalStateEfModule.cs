using Elsa.Persistence.EntityFramework;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

/// <summary>Names and bounded sizes of the recurring schedule tables.</summary>
public static class RuntimeOperationalStateEfModule
{
    public const string RecurringScheduleTableName = "elsa_runtime_recurring_trigger_schedule";
    public const string RecurringScheduleProjectionStateTableName = "elsa_runtime_recurring_schedule_projection_state";
    public const string SchemaVersion = "1.0.0";
    public const string StandaloneScheduleSchemaVersion = "1.1.0";
    public const string SchemaFamily = "RuntimeOperationalState";
    /// <summary>The family's one chain, from this assembly's declaration: what every reader of the family checks and
    /// upcasts through.</summary>
    public static readonly EfSchemaChain Chain = EfSchemaChain.Of(typeof(RuntimeOperationalStateEfModule).Assembly, SchemaFamily);
    public const int IdentityMaximumLength = 128;
    public const int IdentityProjectionMaximumLength = ((IdentityMaximumLength * sizeof(char) + 2) / 3) * 4;
    public const int CompositeIdentityMaximumLength = IdentityMaximumLength * 2 + 8;
    public const int ScopeProjectionMaximumLength = ((256 * sizeof(char) + 2) / 3) * 4;
    public const int OrderKeyMaximumLength = (IdentityMaximumLength + 1) * sizeof(char) * 2;
    // RecurringTriggerSchedule.BuildFanOutId may compose activation, artifact, node, and stimulus identities.
    // Escape expands '%' and ':' to three UTF-16 code units, so this is the exact worst-case bound for four
    // legal 128-code-unit identities and the three separators in the activation-scoped fan-out form.
    public const int RecurringScheduleIdMaximumLength = IdentityMaximumLength * 3 * 4 + 3;
    public const int RecurringScheduleIdProjectionMaximumLength = ((RecurringScheduleIdMaximumLength * sizeof(char) + 2) / 3) * 4;
    public const int RecurringScheduleIdOrderKeyMaximumLength = (RecurringScheduleIdMaximumLength + 1) * sizeof(char) * 2;
}
