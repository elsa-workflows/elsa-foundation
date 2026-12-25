namespace Elsa.Weaver.Core.Sessions;

/// <summary>
/// Preview: a session's recorded state is unreadable, corrupt or incompatible (FR-018), for example a recorded disclosure
/// snapshot whose text no longer matches its digest. Nothing was hydrated, settled or changed; the session is
/// unavailable until its record is repaired. <see cref="Reason"/> names what failed verification.
/// </summary>
public sealed class WeaverSessionUnavailableException : InvalidOperationException
{
    public const string Code = "weaver.session.unavailable_state";

    public WeaverSessionUnavailableException(string sessionId, string reason) : this(sessionId, reason, null)
    {
    }

    /// <param name="innerException">The store or decoding failure that made the recorded state unavailable, if any.</param>
    public WeaverSessionUnavailableException(string sessionId, string reason, Exception? innerException)
        : base($"The recorded state of Weaver session '{sessionId}' is unavailable ({reason}); nothing was changed.", innerException)
    {
        SessionId = sessionId;
        Reason = reason;
    }

    public string SessionId { get; }
    public string Reason { get; }

    /// <summary>The unavailable-state refusal anywhere in a causal chain, including wrapped and aggregated causes.</summary>
    public static WeaverSessionUnavailableException? Find(Exception? exception) => exception switch
    {
        null => null,
        WeaverSessionUnavailableException unavailable => unavailable,
        AggregateException aggregate => aggregate.InnerExceptions.Select(Find).FirstOrDefault(x => x is not null),
        _ => Find(exception.InnerException)
    };
}
