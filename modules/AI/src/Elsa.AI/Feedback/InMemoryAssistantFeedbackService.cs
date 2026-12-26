using System.Collections.Concurrent;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Feedback;
using static Elsa.AI.AssistantIds;

namespace Elsa.AI.Feedback;

internal sealed class InMemoryAssistantFeedbackService(IAssistantAuditSink auditSink) : IAssistantFeedbackService
{
    private readonly ConcurrentDictionary<string, AssistantFeedback> _feedback = new(StringComparer.Ordinal);

    public async Task<AssistantFeedback> AddAsync(AssistantFeedback feedback, CancellationToken cancellationToken = default)
    {
        _feedback[feedback.Id] = feedback;
        await auditSink.EmitAsync(new(
            NewId(),
            AssistantAuditEventKind.FeedbackReceived,
            feedback.SessionId,
            feedback.ActorId,
            "Assistant feedback received.",
            feedback.CreatedAt,
            new Dictionary<string, string> { ["feedbackId"] = feedback.Id, ["messageId"] = feedback.MessageId ?? string.Empty, ["rating"] = feedback.Rating }), cancellationToken);

        return feedback;
    }
}
