using Elsa.Foundation.Identity.Core.Security;
using Microsoft.Extensions.Logging;

namespace Elsa.Foundation.Identity.Security;

/// <summary>Sends an audit event to every registered <see cref="IAuditEventSink"/>.</summary>
public sealed class AuditEventPublisher(IEnumerable<IAuditEventSink> sinks, TimeProvider clock, ILogger<AuditEventPublisher> logger)
{
    public async Task PublishAsync(AuditEventCategory category, string action, AuditEventOutcome outcome, string actor, string target,
        string? tenantId, IReadOnlyDictionary<string, string> detail, CancellationToken cancellationToken = default)
    {
        var auditEvent = new AuditEvent(Guid.NewGuid().ToString("n"), clock.GetUtcNow(), category, action, actor, target, outcome, tenantId, detail);
        foreach (var sink in sinks)
        {
            try
            {
                await sink.EmitAsync(auditEvent, cancellationToken);
            }
            catch (Exception exception) when (!(exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                // The action already happened, so it can't be undone here. The text of the exception may hold what the event must not.
                logger.LogWarning("Audit event {AuditEventId} ({Action}) was not delivered to {Sink} ({FailureType}).",
                    auditEvent.Id, action, sink.GetType().Name, exception.GetType().Name);
            }
        }
    }
}
