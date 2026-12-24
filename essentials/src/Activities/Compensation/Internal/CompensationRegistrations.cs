extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.Compensation.Activities;
using Elsa.Activities.Runtime.Core.Abstractions;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Registered = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Compensation.Internal;

internal static class CompensationRegistrations
{
    private const string Refusal = "Compensation is unavailable on the workflow kernel. Replace this activity to publish the workflow.";

    internal static Registered.ActivityRegistration CreateScope() => Unavailable<CompensationScope>(
        "Elsa.CompensationScope", new(nameof(CompensationScope), Icon: "Undo2"),
        [
            Input<bool>("faultAfterCompensation", nameof(CompensationScope.FaultAfterCompensation), defaultValue: JsonSerializer.SerializeToElement(false)),
            Input<int>("handlerMaxAttempts", nameof(CompensationScope.HandlerMaxAttempts), defaultValue: JsonSerializer.SerializeToElement(3)),
            Input<bool>("confirmOnComplete", nameof(CompensationScope.ConfirmOnComplete), defaultValue: JsonSerializer.SerializeToElement(false)),
            Input<TimeSpan?>("handlerRetryDelay", nameof(CompensationScope.HandlerRetryDelay), isNullable: true,
                defaultValue: JsonSerializer.SerializeToElement("00:00:00"), defaultSyntax: "Literal"),
            Input<double?>("handlerRetryBackoffMultiplier", nameof(CompensationScope.HandlerRetryBackoffMultiplier), isNullable: true,
                defaultValue: JsonSerializer.SerializeToElement(CompensationScope.DefaultHandlerRetryBackoffMultiplier), defaultSyntax: "Literal"),
            Input<TimeSpan?>("handlerRetryMaxDelay", nameof(CompensationScope.HandlerRetryMaxDelay), isNullable: true,
                defaultValue: JsonSerializer.SerializeToElement("00:05:00"), defaultSyntax: "Literal")
        ],
        outcomes: [ActivityOutcomes.Done, CompensationScope.CompensatedOutcome],
        slots: [
            Slot(CompensationScope.StepSlotPrefix, "Steps", "activity"),
            Slot(CompensationScope.CompensationSlotPrefix, "Compensations", "compensation")
        ],
        structure: new(CompensationScope.StructureKind, CompensationScope.StructureSchemaVersion, CompensationScope.DesignerMode),
        sideEffects: Registered.SideEffectProfile.ReplaySafe);

    internal static Registered.ActivityRegistration CreateCompensate() => Unavailable<Compensate>(
        "Elsa.Compensate", TargetPresentation(nameof(Compensate), "Undo", "Compensate requires an enclosing Compensation Scope."),
        [
            Input<string>("scope", nameof(Compensate.Scope), isNullable: true, uiHint: Compensate.TargetUIHint),
            Input<string>("reason", nameof(Compensate.Reason), isNullable: true)
        ]);

    internal static Registered.ActivityRegistration CreateConfirm() => Unavailable<Confirm>(
        "Elsa.Confirm", TargetPresentation(nameof(Confirm), "BadgeCheck", "Confirm requires an enclosing Compensation Scope."),
        [Input<string>("scope", nameof(Confirm.Scope), isNullable: true, uiHint: Confirm.TargetUIHint)]);

    private static Registered.ActivityRegistration Unavailable<T>(
        string key, Registered.ActivityPresentation presentation, IReadOnlyList<Registered.ActivityInputDescriptor> inputs,
        IReadOnlyList<string>? outcomes = null, IReadOnlyList<Registered.ActivitySlotDescriptor>? slots = null,
        Registered.ActivityStructureDescriptor? structure = null, Registered.SideEffectProfile sideEffects = Registered.SideEffectProfile.External)
        where T : StructuralActivity
    {
        var type = typeof(T);
        var result = TypeReferenceFactory.FromClrType(typeof(ActivityUnit), TypeAliasConvention.CanonicalAlias);
        var descriptor = new Registered.ActivityDescriptor(key, ActivityTypeMetadata.GetRegisteredVersion(type), Registered.ActivityKind.Composite,
            inputs, [], outcomes ?? [], slots ?? [], structure, IsTrigger: false, SideEffects: sideEffects, EffectFree: false,
            WaitsOnTimerOnly: false, Background: null, Presentation: presentation)
        {
            Result = new(result.Alias, result.CollectionKind.ToString())
        };
        return new(type, descriptor, static _ => throw new InvalidOperationException(Refusal), unavailable: Refusal);
    }

    private static Registered.ActivityInputDescriptor Input<T>(
        string key, string property, bool isNullable = false, JsonElement? defaultValue = null, string? defaultSyntax = null, string? uiHint = null)
    {
        var type = TypeReferenceFactory.FromClrType(typeof(T), TypeAliasConvention.CanonicalAlias);
        return new(key, type.Alias, Required: false)
        {
            CollectionKind = type.CollectionKind.ToString(),
            DisplayName = property,
            IsNullable = isNullable,
            DefaultValue = defaultValue,
            DefaultSyntax = defaultSyntax,
            UIHint = uiHint
        };
    }

    private static Registered.ActivitySlotDescriptor Slot(string key, string displayName, string childProperty) =>
        new(key, ActivityChildSlotCardinalities.Single, "steps", displayName)
        {
            CollectionProperty = "steps",
            ChildProperty = childProperty,
            LabelProperty = "name",
            SlotNameTemplate = key + "[{name}]"
        };

    private static Registered.ActivityPresentation TargetPresentation(string name, string icon, string description) =>
        new(name, Icon: icon)
        {
            Palette = new([], [], [CompensationScope.ActivityTypeKey], [], description)
        };
}
