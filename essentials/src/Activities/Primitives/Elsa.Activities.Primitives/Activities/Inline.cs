extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Registered = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Primitives.Activities;

/// <summary>
/// Runs a small inline expression/code step and surfaces its value as the activity result. The inline
/// step is authored as an expression binding on <see cref="Expression"/> (Literal, JavaScript, Liquid,
/// …); the runtime evaluates it through the existing activity-input expression path — the same path that
/// feeds <see cref="WriteLine"/>'s <c>Text</c> — so no new expression engine is introduced. The
/// evaluated value is hydrated onto the ordinary <see cref="Expression"/> property and returned as one
/// atomic typed result for downstream capture/binding.
/// </summary>
/// <remarks>
/// Ported from elsa-core's <c>Inline</c>/<c>RunInlineActivity</c> concept and adapted to this repo's
/// model: rather than carrying a host-side delegate, the inline step rides the canonical portable
/// expression input-binding pipeline. The runtime evaluates the binding before activation, pins the
/// materialized value in the invocation snapshot, and hydrates this transient activity exactly once.
/// The result type is <see cref="object"/> so any expression-produced value flows through unchanged.
/// </remarks>
// ReplaySafe (#2581): the body only returns the value already materialized for Expression. Under the D-2 execution
// contract (ADR 0045 §3, ADR 0092 decisions 8 and 9) that value is recorded in the invocation's input snapshot and is
// not re-evaluated when the invocation is retried or recovered, so a re-run returns the same value even though the
// expression may read the clock or randomness (spec 1223 FR-020, FR-031). Secret bindings are refused above.
[RefusesSecretBinding(nameof(Expression), SecretBindingRefusalReason.EchoedToOutput)]
[Activity(TypeKey, Icon = Icon)]
[ActivityOutcome("Done")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class Inline : Activity<object?>, Registered.IActivity
{
    private const string TypeKey = "Elsa.Inline";
    private const string Icon = "Braces";

    internal static Registered.ActivityRegistration Register()
    {
        var type = typeof(Inline);
        var value = TypeReferenceFactory.FromClrType(typeof(object), TypeAliasConvention.CanonicalAlias);
        var input = new Registered.ActivityInputDescriptor(nameof(Expression), value.Alias, Required: false)
        {
            CollectionKind = value.CollectionKind.ToString(), IsNullable = true, DisplayName = nameof(Expression),
            SecretBindingRefusal = Registered.SecretBindingRefusalReason.EchoedToOutput
        };
        var descriptor = new Registered.ActivityDescriptor(TypeKey, ActivityTypeMetadata.GetRegisteredVersion(type),
            Registered.ActivityKind.Leaf, [input], [], ["Done"], [], Structure: null, IsTrigger: false,
            Registered.SideEffectProfile.ReplaySafe, EffectFree: false, WaitsOnTimerOnly: false, Background: null,
            new Registered.ActivityPresentation(nameof(Inline), Icon: Icon))
        {
            Result = new Registered.ActivityResultDescriptor(value.Alias, value.CollectionKind.ToString())
        };
        return new Registered.ActivityRegistration(type, descriptor, static _ => new Inline());
    }

    /// <summary>The already-materialized inline expression/code value.</summary>
    [ActivityInput(Key = nameof(Expression))]
    [Registered.ActivityInput(Key = nameof(Expression))]
    public object? Expression { get; set; }

    /// <summary>Completes with the expression value already materialized by the input-binding pipeline.</summary>
    protected override ValueTask<ActivityTransition<object?>> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(ActivityTransition.Complete(Expression));

    ValueTask<Registered.ActivityTransition> Registered.IActivity.ExecuteAsync(Registered.ActivityExecutionContext context) =>
        ValueTask.FromResult(new Registered.ActivityTransition(Registered.ActivityTransitionKind.Complete,
            JsonSerializer.SerializeToElement(Expression, JsonBaseline.Options)));
}
