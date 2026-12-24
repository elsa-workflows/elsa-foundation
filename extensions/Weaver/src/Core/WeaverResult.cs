using System.Text.Json.Serialization;

namespace Elsa.Weaver.Core;

public sealed record WeaverResult<T>(T? Value, WeaverError? Error)
{
    public bool Succeeded => Error is null;

    public static WeaverResult<T> Success(T value) => new(value, null);

    public static WeaverResult<T> Failure(string code, string message, int statusCode = 400) => new(default, new(code, message, statusCode));
}

public sealed record WeaverError(string Code, string Message, int StatusCode = 400)
{
    /// <summary>
    /// Preview: what a <c>weaver.context.disclosure_budget_exceeded</c> refusal reached. The session limits, recorded on the
    /// session and offered a continuation: <c>snapshots</c> (64 distinct snapshots) and <c>bytes</c> (8 MiB of recorded
    /// disclosure, with less than 64 KiB left, so the session is treated as full). Refusals of one disclosure, never recorded:
    /// <c>snapshot-too-large</c> (larger than any session can record) and <c>snapshot-does-not-fit</c> (larger than the room
    /// left in a session that is not full). Null for every other error.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Limit { get; init; }
}
