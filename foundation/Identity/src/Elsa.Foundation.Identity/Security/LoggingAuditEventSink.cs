using Elsa.Foundation.Identity.Core.Security;
using Microsoft.Extensions.Logging;

namespace Elsa.Foundation.Identity.Security;

/// <summary>Writes audit events to the host's log, each part as an attribute of its own, so any logging provider can export them.</summary>
internal sealed class LoggingAuditEventSink(ILoggerFactory loggers) : IAuditEventSink
{
    /// <summary>Operators filter on this category, so it doesn't follow the name of the class.</summary>
    internal const string Category = "Elsa.Audit";

    private readonly ILogger _logger = loggers.CreateLogger(Category);

    public ValueTask EmitAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        List<KeyValuePair<string, object?>> attributes =
        [
            new("AuditEventId", auditEvent.Id),
            new("Timestamp", auditEvent.Timestamp),
            new("AuditCategory", auditEvent.Category.ToString()),
            new("Action", auditEvent.Action),
            new("Outcome", auditEvent.Outcome.ToString()),
            new("Actor", auditEvent.Actor),
            new("Target", auditEvent.Target),
            new("TenantId", auditEvent.TenantId),
            .. auditEvent.Detail.Select(item => new KeyValuePair<string, object?>(item.Key, item.Value))
        ];
        _logger.Log(LogLevel.Information, new EventId(0, auditEvent.Action), attributes, exception: null,
            static (values, _) => string.Join(' ', values.Select(value => $"{value.Key}={value.Value}")));
        return ValueTask.CompletedTask;
    }
}
