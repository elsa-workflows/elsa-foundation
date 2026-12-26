using System.Text;
using System.Text.Json;

namespace Elsa.Workflows.Runtime.Core.UserTasks;

/// <summary>Shared validation and recovery rules for the retained User Task journal.</summary>
public static class UserTaskJournalProtocol
{
    /// <summary>Validates data before it is committed to the journal and passed through activity work.</summary>
    public static void ValidateData(JsonElement value)
    {
        var raw = value.GetRawText();
        // A task response must fit the Actor's nested job result envelope.
        const int maximumBytes = 64 * 1024;
        if (Encoding.UTF8.GetByteCount(raw) > maximumBytes)
            throw new UserTaskException("validation", "Task data must be 64 KiB or less.");
        try
        {
            using var document = JsonDocument.Parse(raw, new() { AllowDuplicateProperties = false });
        }
        catch (JsonException)
        {
            throw new UserTaskException("validation", "Task data must use unique field names.");
        }
    }

    /// <summary>Identifies a temporary failure so a journal operation can be safely retried.</summary>
    public static bool IsTemporarilyUnavailable(Exception exception, CancellationToken cancellationToken)
    {
        if (exception is JsonException or InvalidDataException or ArgumentException or NotSupportedException) return false;
        if (exception is OperationCanceledException) return !cancellationToken.IsCancellationRequested;
        if (exception is TimeoutException or IOException or System.Data.Common.DbException || exception is UserTaskException { Code: "unavailable" }) return true;
        return exception is InvalidOperationException && exception.InnerException is { } inner &&
            (IsTemporarilyUnavailable(inner, cancellationToken) || inner is InvalidOperationException { InnerException: null });
    }
}
