using System.Text.Encodings.Web;
using System.Text.Json;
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
        Entry entry =
        [
            new("AuditEventId", auditEvent.Id),
            new("Timestamp", auditEvent.Timestamp.ToString("O")),
            new("AuditCategory", auditEvent.Category.ToString()),
            new("Action", auditEvent.Action),
            new("Outcome", auditEvent.Outcome.ToString()),
            new("Actor", auditEvent.Actor),
            new("Target", auditEvent.Target),
            new("TenantId", auditEvent.TenantId),
            .. auditEvent.Detail.Select(item => new KeyValuePair<string, object?>(item.Key, item.Value))
        ];
        _logger.Log(LogLevel.Information, new EventId(0, auditEvent.Action), entry, exception: null, static (state, _) => state.ToString());
        return ValueTask.CompletedTask;
    }

    private sealed class Entry : List<KeyValuePair<string, object?>>
    {
        // Quoted and escaped: an id from the address of a request must not be able to add a line or a part to a plain text log.
        private static readonly JsonSerializerOptions Quoting = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        public override string ToString() => string.Join(' ', this.Select(part => $"{part.Key}={JsonSerializer.Serialize(part.Value, Quoting)}"));
    }
}
