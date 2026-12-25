using System.Text.Json;
using Elsa3.Mapping.ActivityMap.Rewrites;
using Elsa3.Models;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.Conversion;

internal sealed partial class Elsa3ActivityNormalizer
{
    private const string LogPersistenceConfig = "logPersistenceConfig";

    /// <summary>The setting's name before Elsa 3.3.</summary>
    private const string LogPersistenceMode = "logPersistenceMode";

    private const string LogPersistenceGuidance =
        "Elsa 4 records no input or output values of a published workflow until someone turns recording on. A value Elsa 3 " +
        "was told to leave out is therefore not recorded either: before you turn recording on for the converted workflow, " +
        "mark that input or output as sensitive. The mark also leaves out the values it was computed from. When you need the values Elsa 3 was told to keep, turn recording on.";

    private static void CheckLogPersistence(Elsa3ConversionPlan plan)
    {
        foreach (var member in (string[])[LogPersistenceConfig, LogPersistenceMode])
            if (plan.Definition.CustomProperties.TryGetValue(member, out var settings) && ChoosesLogPersistence(settings))
                plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(plan, Elsa3MigrationDiagnosticSeverity.Warning, LogPersistenceNotCarried,
                    "The workflow chooses which values the Elsa 3 log keeps. That choice is not carried over.",
                    LogPersistenceGuidance, $"$.customProperties.{member}"));
    }

    private static void CheckLogPersistence(Elsa3RewriteContext context)
    {
        Check(LogPersistenceConfig, context.Activity.CustomProperties?.LogPersistenceConfig);
        Check(LogPersistenceMode, context.Activity.CustomProperties?.LogPersistenceMode);

        void Check(string member, JsonElement? settings)
        {
            if (settings is { } chosen && ChoosesLogPersistence(chosen))
                context.Warning(LogPersistenceNotCarried,
                    "This activity chooses which of its values the Elsa 3 log keeps. That choice is not carried over.",
                    LogPersistenceGuidance, $"customProperties.{member}");
        }
    }

    /// <summary>Whether any value has a setting of its own. <c>Inherit</c> is the setting of the workflow or host, so it is none.</summary>
    private static bool ChoosesLogPersistence(JsonElement settings) => settings.ValueKind switch
    {
        JsonValueKind.Object when settings.TryGetProperty("strategyType", out var strategy) =>
            strategy.ValueKind == JsonValueKind.String && TypeReference(strategy.GetString()!).TypeName != "Elsa.Workflows.LogPersistence.Strategies.Inherit" ||
            settings.TryGetProperty("expression", out var expression) && expression.ValueKind == JsonValueKind.Object,
        JsonValueKind.Object => settings.EnumerateObject().Any(member => ChoosesLogPersistence(member.Value)),
        JsonValueKind.String => !settings.ValueEquals("Inherit"),
        _ => false
    };
}
