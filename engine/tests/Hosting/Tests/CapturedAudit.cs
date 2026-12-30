using Elsa.Foundation.Identity.Core.Security;

namespace Elsa.Workflows.Engine.Hosting.Tests;

internal sealed class CapturedAudit : IAuditEventSink
{
    public List<AuditEvent> Items { get; } = [];

    public ValueTask EmitAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        Items.Add(auditEvent);
        return ValueTask.CompletedTask;
    }
}
