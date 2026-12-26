namespace Elsa.AI.Core.Feedback;

public interface IAssistantFeedbackService
{
    Task<AssistantFeedback> AddAsync(AssistantFeedback feedback, CancellationToken cancellationToken = default);
}

public sealed record AssistantFeedback(
    string Id,
    string SessionId,
    string? MessageId,
    string Rating,
    string? Comment,
    string? ActorId,
    DateTimeOffset CreatedAt);
