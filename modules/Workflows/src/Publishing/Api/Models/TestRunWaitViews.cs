using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Publishing.Api.Models;

internal sealed record TestRunWaitsRequest(string TestRunId);
internal sealed record TestRunWaitsView(IReadOnlyCollection<TestRunWaitView> Waits);
internal sealed record TestRunWaitView(string WaitId, string NodeId, string Label, string? DriverId,
    bool IsAvailable, string? Reason, IReadOnlyCollection<TestRunTriggerMode> Modes);
internal sealed record TestRunEventRequest(string TestRunId, string WaitId, string DeliveryId, string ModeId, JsonElement? Data = null);
internal sealed record TestRunEventView(string Status, string? Reason = null);
