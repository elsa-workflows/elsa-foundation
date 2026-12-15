using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>A Test Run trigger driver that prepares a request stimulus and presents the runtime's held reply.</summary>
/// <typeparam name="TReply">The selected runtime's generic reply value.</typeparam>
public interface ITestRunRequestDriver<in TReply> : ITestRunTriggerDriver
{
    /// <summary>Whether the exact selected trigger binding requires a held reply.</summary>
    bool HoldsReply(IReadOnlyDictionary<string, string> triggerMetadata);

    /// <summary>Encodes the captured request as the trigger activity's detached stimulus.</summary>
    JsonElement EncodeStimulus(JsonElement? stimulus);

    /// <summary>Presents the reply from the isolated run using the driver's protocol.</summary>
    WorkflowTestRunHttpReply PresentReply(TReply reply);
}
