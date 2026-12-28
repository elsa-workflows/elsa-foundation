using System.Text.Json;
using Elsa.Primitives.Models;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>Structured module-owned matching rule over one canonical string configuration field.</summary>
internal sealed record RuntimeWorkflowSubscriptionSource(string TriggerTypeKey, int TriggerSchemaVersion, string ConfigurationField, string ConfigurationValue,
    string SourceFamily, ValueTypeDescriptor PayloadSchema, JsonElement Payload, JsonElement Metadata);
