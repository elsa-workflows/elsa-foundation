using System.Collections.Concurrent;
using Elsa.Weaver.Core.Audit;
using Elsa.Weaver.Core.Feedback;
using static Elsa.Weaver.WeaverIds;

namespace Elsa.Weaver.Feedback;

internal sealed class InMemoryWeaverFeedbackService(IWeaverAuditSink auditSink) : IWeaverFeedbackService
{
    private readonly ConcurrentDictionary<string, WeaverFeedback> _feedback = new(StringComparer.Ordinal);

    public async Task<WeaverFeedback> AddAsync(WeaverFeedback feedback, CancellationToken cancellationToken = default)
    {
        _feedback[feedback.Id] = feedback;
        await auditSink.EmitAsync(new(
            NewId(),
            WeaverAuditEventKind.FeedbackReceived,
            feedback.SessionId,
            feedback.ActorId,
            "Weaver feedback received.",
            feedback.CreatedAt,
            new Dictionary<string, string> { ["feedbackId"] = feedback.Id, ["messageId"] = feedback.MessageId ?? string.Empty, ["rating"] = feedback.Rating }), cancellationToken);

        return feedback;
    }
}
