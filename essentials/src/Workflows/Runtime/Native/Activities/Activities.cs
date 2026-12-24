using System.Text.Json.Nodes;

namespace Kernel.Native;

// ---- primitives ------------------------------------------------------------------------------------------------------

/// <summary>A variable write is an engine intrinsic: the interpreter applies it, as Elsa 4's Set intrinsic.</summary>
public sealed class SetVariable : ActivityBase, IIntrinsic
{
    [Input] public string Name { get; set; } = "";
    [Input] public JsonNode? Value { get; set; }
}

/// <summary>A side effect that is not safe to replay: a call to a partner that is not idempotent. The host performs it.</summary>
[External]
public sealed class SendNotification : Activity
{
    [Input] public string? Message { get; set; }
    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) => new(Complete());
}

/// <summary>Slow external work. Background: it runs as the kernel's background job, so the instance still takes a cancel or a timer meanwhile.</summary>
[Background]
public sealed class CallService : Activity<string>
{
    [Input] public string Service { get; set; } = "";
    [Input] public long Milliseconds { get; set; }

    protected override async ValueTask<Transition> ExecuteAsync(ActivityContext context)
    {
        if (Milliseconds > 0) await Task.Delay(TimeSpan.FromMilliseconds(Milliseconds), context.CancellationToken);
        return Complete($"answer of {Service}");
    }
}

/// <summary>How an event's correlation id becomes a kernel key (spec 1259).</summary>
internal static class EventCorrelation
{
    /// <summary>The key every Event wait, Event start and uncorrelated publish of <paramref name="name"/> uses.</summary>
    public static string Key(string name) => "event:" + name;

    internal static string? LegacyTestWaitLabel(string key) =>
        key.StartsWith("event:", StringComparison.Ordinal) ? key["event:".Length..] : null;

    /// <summary>
    /// The key of a correlated publish and of the waits that hold its correlation id. Name and id are hashed together,
    /// the name prefixed by its length so no two pairs read alike, so the key has one fixed length whatever the name. It
    /// does not start with <c>event:</c>, so Event starts and the standalone event relay never hear it.
    /// </summary>
    public static string Key(string name, string correlationId) =>
        "event-correlation:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(FormattableString.Invariant($"{name.Length}:{name}{correlationId}"))));
}
