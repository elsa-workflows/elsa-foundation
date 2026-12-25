namespace Elsa.Weaver.Core.Feedback;

public interface IWeaverFeedbackService
{
    Task<WeaverFeedback> AddAsync(WeaverFeedback feedback, CancellationToken cancellationToken = default);
}

public sealed record WeaverFeedback(
    string Id,
    string SessionId,
    string? MessageId,
    string Rating,
    string? Comment,
    string? ActorId,
    DateTimeOffset CreatedAt);
