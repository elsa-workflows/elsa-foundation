using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.SchemaFinalization;
using Elsa.Persistence.Schema.SchemaFinalization;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

/// <summary>Checks required formats and selects the adopted stamp for tracked writes, preserving predecessor content.</summary>
internal static class RuntimeSchemaWriteVersion
{
    internal static string For(RuntimeDbContext context, string familyName, string minimum, string? storedVersion = null)
    {
        if (!string.IsNullOrEmpty(storedVersion) && Version.Parse(storedVersion) > Version.Parse(minimum))
            minimum = storedVersion;
        var gate = FindGate(context);
        if (gate is null) return minimum;
        var family = gate.StateOf(familyName)
            ?? throw new InvalidOperationException($"The {familyName} family has not been admitted by its schema gate.");
        if (family.WritesRefused)
            throw new EfSchemaFamilyWritesRefusedException(familyName, family.WriteVersion,
                family.UnreadableFinalizedVersion!, family.ReadableVersions);
        if (Version.Parse(family.WriteVersion) < Version.Parse(minimum))
            throw new EfSchemaWriteRefusedException(familyName, family.WriteVersion, minimum);
        return family.WriteVersion;
    }

    /// <summary>All writers in the protected EF ingress profile must be ready before any responsibility is accepted.</summary>
    internal static bool SupportsIngress(RuntimeDbContext context) =>
        CanWrite(context, StandaloneTriggersEfModule.SchemaFamily, StandaloneTriggersEfModule.SchemaVersion) &&
        CanWrite(context, RuntimeTriggerBindingEfModule.SchemaFamily, RuntimeTriggerBindingEfModule.SchemaVersion) &&
        CanWrite(context, RuntimePostCommitOutboxEfModule.SchemaFamily, RuntimePostCommitOutboxEfModule.SchemaVersion) &&
        CanWrite(context, RuntimeArtifactEfModule.SchemaFamily, RuntimeArtifactEfModule.SchemaVersion) &&
        CanWrite(context, RuntimeOperationalStateEfModule.SchemaFamily, RuntimeOperationalStateEfModule.SchemaVersion);

    internal static bool SupportsAuthoredEventCohorts(RuntimeDbContext context) =>
        CanWrite(context, RuntimeAuthoredEventCohortEfModule.SchemaFamily, RuntimeAuthoredEventCohortEfModule.SchemaVersion);

    internal static string Standalone(RuntimeDbContext context, string? storedVersion = null) =>
        For(context, StandaloneTriggersEfModule.SchemaFamily, StandaloneTriggersEfModule.SchemaVersion, storedVersion);
    internal static string TriggerBinding(RuntimeDbContext context, string? storedVersion = null) =>
        For(context, RuntimeTriggerBindingEfModule.SchemaFamily, RuntimeTriggerBindingEfModule.SchemaVersion, storedVersion);
    private static bool CanWrite(RuntimeDbContext context, string familyName, string minimum)
    {
        var gate = FindGate(context);
        if (gate is not null && gate.StateOf(familyName) is null) return false;
        try { _ = For(context, familyName, minimum); return true; }
        catch (EfSchemaWriteRefusedException) { return false; }
    }

    private static EfSchemaModuleGate? FindGate(RuntimeDbContext context) =>
        context.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider?
            .GetService<EfSchemaFinalizationGates>()?.FindModuleGate(context.GetType());

    internal static string Artifact(RuntimeDbContext context, string? storedVersion = null) =>
        For(context, RuntimeArtifactEfModule.SchemaFamily, RuntimeArtifactEfModule.SchemaVersion, storedVersion);
    internal static string Outbox(RuntimeDbContext context) =>
        For(context, RuntimePostCommitOutboxEfModule.SchemaFamily, RuntimePostCommitOutboxEfModule.SchemaVersion);
    internal static string Operational(RuntimeDbContext context, string? storedVersion = null) =>
        For(context, RuntimeOperationalStateEfModule.SchemaFamily, RuntimeOperationalStateEfModule.SchemaVersion, storedVersion);
}
