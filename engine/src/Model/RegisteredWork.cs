using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Contract = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model;

/// <param name="TimeLimit">How long each attempt may run. The job may wait for a host for any time.</param>
internal sealed record RegisteredWorkRequest(string Name, JsonNode? Arguments, string Node, string WaitId, string EffectKey, TimeSpan TimeLimit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PublicWaitId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OpeningWaitPrefix = null);

internal sealed record OpeningWaitHandle(string Id, string Prefix);

internal sealed partial class Frame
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
    /// <summary>The error of a job that ran longer than its time limit.</summary>
    internal const string TimeoutError = "The background job ran out of time.";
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
            EffectKeyOf(frame, IterationPath(frame)) + "/work/" + wait,
            work.Timeout ?? RegisteredWork.DefaultTimeout, publicWait == wait ? null : publicWait, work.OpeningWaitPrefix);
        var key = RegisteredWork.Key(wait);
        var pool = options.JobPool?.Invoke(work.Name);
        turn.StartRegisteredWork(key, arguments, NoDeadline, pool);
        _s.Waits[wait] = new(frame.Id, RegisteredWork.Kind, key)
        {
            OpeningWaitPrefix = arguments.OpeningWaitPrefix,
            PublicWaitId = arguments.OpeningWaitPrefix is null ? null : arguments.PublicWaitId,
            Job = turn.SavesWaitRecipes
                ? new Contract.JobSpec(key, JsonSerializer.Serialize(arguments)) { Deadline = checked(turn.Now + (long)NoDeadline.TotalMilliseconds), Pool = pool }
                : null
        };
    }

    private bool HandleRegisteredWork(Contract.JobFinished result)
    {
        if (RegisteredWork.WaitId(result.Key) is not { } id) return false;
        if (_s.Waits.TryGetValue(id, out var wait) && wait.Kind == RegisteredWork.Kind && wait.Key == result.Key)
            Resume(id, Values.From(result));
        return true;
    }
}
