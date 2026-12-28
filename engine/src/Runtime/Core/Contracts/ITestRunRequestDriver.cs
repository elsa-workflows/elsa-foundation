using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>A Test Run trigger driver that can hold its request open for a reply.</summary>
public interface ITestRunRequestDriver : ITestRunTriggerDriver
{
    bool HoldsReply(IReadOnlyDictionary<string, string> triggerMetadata);
}

/// <summary>Captures the reply to a held Test Run request in the module's protocol.</summary>
/// <typeparam name="TReply">The selected runtime's generic reply value.</typeparam>
public interface ITestRunRequestDriver<in TReply> : ITestRunRequestDriver
{
    WorkflowTestRunHeldReply CaptureReply(TReply reply, bool ownerAccepted);
}
