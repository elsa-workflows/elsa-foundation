extern alias ActivityContracts;

using System.Globalization;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Constants;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.ControlFlow.Loops;

internal static class RegisteredLoop
{
    internal static readonly JsonSerializerOptions StateJson = new(JsonSerializerDefaults.Web);

    internal static string? Body(Contracts.CompositeContext context, string slot) => context.Children(slot).SingleOrDefault();

    internal static void ValidateBody(Contracts.CompositePublication publication, string activity, string slot)
    {
        var compiled = publication.Read<LoopExecutableStructure>() ??
            throw new Contracts.CompositeStructureException($"{activity} requires a compiled structure. Republish the workflow from source.");
        publication.RequireChildren(activity, [(slot, compiled.Body)]);
    }

    internal static T Read<T>(Contracts.CompositeContext context, string key, T defaultValue) =>
        context.Input(key) is { ValueKind: not JsonValueKind.Null } value ? value.Deserialize<T>(StateJson)! : defaultValue;

    internal static bool Stop(Contracts.CompositeContext context, Contracts.ChildCompleted child)
    {
        if (context.CompleteIfDescendantFaulted()) return true;
        if (!(child.Outcomes ?? [child.Outcome]).Contains(ActivityOutcomes.Break, StringComparer.Ordinal)) return false;
        context.Complete();
        return true;
    }

    internal static Contracts.StructureMigration? KeepBody(Contracts.StructureMove move) =>
        move.From<LoopExecutableStructure>()?.Body is { } before && before == move.To<LoopExecutableStructure>()?.Body
            ? new(move.State)
            : null;

    internal static string Iteration(int index) => index.ToString(CultureInfo.InvariantCulture);

    internal static JsonElement? PrepareConditionalRetry(JsonElement? state, Contracts.ChildActivation child)
    {
        var pass = state?.Deserialize<LoopPass>(StateJson);
        return pass is { Body.Length: > 0 } && pass.Body == child.Child &&
            child.Tag == Iteration(pass.Iteration) && child.Variables.Count == 0 ? state : null;
    }

    internal static long? RecoveryPosition(int version, JsonElement state, Contracts.ChildActivation child) =>
        version == 1 && state.Deserialize<LoopPass>(StateJson) is { Iteration: > 0 } pass &&
        pass.Body == child.Child && child.Tag == Iteration(pass.Iteration) && child.Variables.Count == 0
            ? pass.Iteration - 1L
            : null;

    internal static void ScheduleConditional(Contracts.CompositeContext context, LoopPass? previous, string slot)
    {
        var body = Body(context, slot);
        if (body is null)
        {
            context.Complete();
            return;
        }
        var next = new LoopPass(body, (previous?.Iteration ?? 0) + 1);
        context.SetState(next);
        context.Schedule(body, Iteration(next.Iteration));
    }

    internal sealed record LoopPass(string Body, int Iteration);
}
