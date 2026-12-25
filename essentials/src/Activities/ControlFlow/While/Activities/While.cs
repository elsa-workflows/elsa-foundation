using System.Text.Json;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.ControlFlow.Loops;
using Elsa.Workflows.Runtime.Core.Constants;

namespace Elsa.Activities.While.Activities;

/// <summary>
/// Conditional-loop composite. Evaluates a boolean <see cref="Condition"/> input <b>before</b> each pass
/// and, while it holds, schedules the single <c>Body</c> branch (in the <see cref="BodySlotName"/> child
/// slot). The condition is re-evaluated on entry and again after every body completion, so the body runs
/// zero or more times: a condition that is false on entry completes the composite immediately without ever
/// running the body. The composite completes with a <see cref="ActivityOutcomes.Done"/> outcome once the
/// condition no longer holds.
/// </summary>
/// <remarks>
/// <para>
/// Each pass schedules a fresh body activation with a distinct tag. The composite stores its current
/// pass and validates the tag before advancing. <c>While</c> declares no per-iteration item or index.
/// The tag identifies the current iteration when execution resumes.
/// </para>
/// <para>
/// <b>What the body can change to make the loop terminate.</b> The runtime re-materializes this
/// composite's inputs before every condition re-evaluation, drawing them from persisted runtime state.
/// So the condition terminates the loop when it reads state the body actually <em>persists</em> per pass:
/// an <b>activity output</b> the body produces (e.g. a counter activity whose output the condition
/// compares), or a <b>container-scoped variable</b> the body mutates (scope mutations are
/// written back and re-projected each pass). For example, a body that produces output <c>count</c> with a
/// condition <c>count &lt; 3</c> runs three times and then stops.
/// </para>
/// <para>
/// A <b>workflow-scope</b> variable mutated mid-run by the body (e.g. via a SetVariable activity) also drives
/// the condition: the mutation is persisted as a durable value and re-projected into <c>variables.*</c> each
/// pass (#286 mid-run write-back), so a <c>While</c> whose condition reads a workflow-scope variable the body
/// updates terminates just like the activity-output and container-scoped-variable cases.
/// </para>
/// <para>
/// An unbound or null <see cref="Condition"/> resolves to <c>false</c> (the default of <c>bool</c>),
/// mirroring <c>If</c>: a <c>While</c> with no condition wired up never runs its body and completes
/// immediately.
/// </para>
/// </remarks>
[RepeatableCompositeInputs(onBodyCompleted: true)]
[Activity("Elsa.While", Icon = "Repeat")]
[ActivityStructure("elsa.while.structure", "1.0.0")]
[ActivityChildSlot("While.Body", "body", "Body", ActivityChildSlotCardinalities.Single)]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class While : CompositeActivity, ICompositePublicationValidation
{
    public const string BodySlotName = "While.Body";
    public const string StructureKind = "elsa.while.structure";
    public const string StructureSchemaVersion = "1.0.0";

    /// <summary>The boolean condition evaluated before each pass; the body runs while it holds.</summary>
    [ActivityInput]
    public bool Condition { get; set; }

    public override string? IterationOf(JsonElement? state, ChildActivation child) => child.Tag;

    void ICompositePublicationValidation.ValidatePublication(CompositePublication publication) =>
        RegisteredLoop.ValidateBody(publication, nameof(While), BodySlotName);

    public override void Execute(CompositeContext context)
    {
        if (!RegisteredLoop.Read(context, nameof(Condition), false)) context.Complete();
        else RegisteredLoop.ScheduleConditional(context, null, BodySlotName);
    }

    public override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        var pass = context.GetState<RegisteredLoop.LoopPass>();
        if (pass?.Body != child.Child || child.Tag != RegisteredLoop.Iteration(pass.Iteration) || RegisteredLoop.Stop(context, child)) return;
        if (RegisteredLoop.Read(context, nameof(Condition), false)) RegisteredLoop.ScheduleConditional(context, pass, BodySlotName);
        else context.Complete();
    }

    public override JsonElement? PrepareRetry(JsonElement? state, ChildActivation child) =>
        RegisteredLoop.PrepareConditionalRetry(state, child);

    public override StructureMigration MigrateStructure(StructureMove move) =>
        RegisteredLoop.KeepBody(move) ?? base.MigrateStructure(move);
}
