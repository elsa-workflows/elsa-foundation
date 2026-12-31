using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Workflows.Dashboard.Core;

/// <summary>Keeps the dashboard's camel-case enum names in generated and reflection-based JSON.</summary>
public sealed class WorkflowDashboardEnumConverter<TEnum>()
    : JsonStringEnumConverter<TEnum>(JsonNamingPolicy.CamelCase) where TEnum : struct, Enum;
