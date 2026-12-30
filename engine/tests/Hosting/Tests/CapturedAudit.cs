using System.Collections.Concurrent;
using Elsa.Foundation.Identity.Core.Security;

namespace Elsa.Workflows.Engine.Hosting.Tests;

internal sealed class CapturedAudit : IAuditEventSink
{
    public IReadOnlyList<AuditEvent> Items => [.. _items];

    private readonly ConcurrentQueue<AuditEvent> _items = new();

    public ValueTask EmitAsync(AuditEvent auditEvent)
    {
        _items.Enqueue(auditEvent);
        return ValueTask.CompletedTask;
    }
}
