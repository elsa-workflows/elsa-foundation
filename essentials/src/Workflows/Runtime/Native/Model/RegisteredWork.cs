using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native;

internal sealed record RegisteredWorkRequest(string Name, JsonNode? Arguments, string Node, string WaitId, string EffectKey,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PublicWaitId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OpeningWaitPrefix = null);

internal sealed record OpeningWaitHandle(string Id, string Prefix);

public sealed partial class Frame
{
    // The module's wait identity survives new physical work deliveries on the same activity frame.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? RegisteredWorkPublicWaitId { get; set; }

    [JsonIgnore]
    internal OpeningWaitHandle? OpeningWait { get; set; }
}

internal static class RegisteredWork
{
    internal const string Kind = "registered-work";
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);
    private const string Prefix = Kind + "/";

    internal static string Key(string wait) => Prefix + wait;
    internal static string? WaitId(string key) => key.StartsWith(Prefix, StringComparison.Ordinal) ? key[Prefix.Length..] : null;
}

internal sealed partial class Burst
{
    private void RegisterWork(Frame frame, string wait, RegisteredWorkTrigger work)
    {
        var publicWait = frame.RegisteredWorkPublicWaitId ?? wait;
        if (work.OpeningWaitPrefix is { } prefix)
            publicWait = frame.OpeningWait is { } opening && opening.Prefix == prefix ? opening.Id : wait;
        frame.RegisteredWorkPublicWaitId = publicWait;
        var arguments = new RegisteredWorkRequest(work.Name, work.Arguments, frame.Node, wait,
            EffectKeyOf(frame, IterationPath(frame)) + "/work/" + wait, publicWait == wait ? null : publicWait, work.OpeningWaitPrefix);
        var timeout = work.Timeout ?? RegisteredWork.DefaultTimeout;
        // Durable deadlines have millisecond resolution. Keep a positive sub-millisecond request positive.
        var budget = (long)Math.Ceiling(timeout.TotalMilliseconds);
        var deadline = checked(turn.Now + budget);
        if (HasJobSlot())
        {
            IssueRegisteredWork(frame.Id, arguments, TimeSpan.FromMilliseconds(budget), deadline);
            return;
        }

        // Registering the wait starts its original timeout budget, including time queued for a slot.
        var timer = turn.SendToSelf(NativeKinds.Timer, new TimerFired(wait), deadline);
        _s.Waits[wait] = new(frame.Id, "timer", timer)
        {
            Due = deadline,
            PendingRegisteredWork = arguments,
            OpeningWaitPrefix = arguments.OpeningWaitPrefix,
            PublicWaitId = arguments.OpeningWaitPrefix is null ? null : arguments.PublicWaitId
        };
    }

    private KeyValuePair<string, WaitEntry>? NextStagedRegisteredWork()
    {
        foreach (var entry in _s.Waits)
            if (entry.Value.PendingRegisteredWork is not null &&
                !_s.Agenda.Exists(work => work.Resume && !work.Gone && work.Frame == entry.Value.Frame))
                return entry;
        return null;
    }

    private void IssueStagedRegisteredWork(string id, WaitEntry wait)
    {
        TimeSpan? remaining = null;
        if (wait.Due is { } due)
        {
            turn.Recall(wait.Key);
            if (due <= turn.Now)
            {
                _s.Waits[id] = wait with { Key = "" };
                Resume(id, null);
                return;
            }
            remaining = TimeSpan.FromMilliseconds(due - turn.Now);
        }
        IssueRegisteredWork(wait.Frame, wait.PendingRegisteredWork!, remaining, wait.Due);
    }

    private void IssueRegisteredWork(string frame, RegisteredWorkRequest arguments, TimeSpan? timeout, long? deadline)
    {
        var key = RegisteredWork.Key(arguments.WaitId);
        turn.StartRegisteredWork(key, arguments, timeout);
        if (options.MaxOutstandingJobs != int.MaxValue) _releasedJobSlots.Add(key);
        _s.Waits[arguments.WaitId] = new(frame, RegisteredWork.Kind, key)
        {
            OpeningWaitPrefix = arguments.OpeningWaitPrefix,
            PublicWaitId = arguments.OpeningWaitPrefix is null ? null : arguments.PublicWaitId,
            Job = turn.SavesWaitRecipes
                ? new Contract.JobSpec(key, JsonSerializer.Serialize(arguments)) { Deadline = deadline }
                : null
        };
    }

    private bool HandleRegisteredWork(Contract.JobFinished result)
    {
        if (RegisteredWork.WaitId(result.Key) is not { } id) return false;
        if (_s.Waits.TryGetValue(id, out var wait) && wait.Kind == RegisteredWork.Kind && wait.PendingRegisteredWork is null && wait.Key == result.Key)
            Resume(id, Values.From(result));
        return true;
    }
}
