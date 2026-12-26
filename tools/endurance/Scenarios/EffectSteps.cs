using Elsa.Workflows;

namespace Elsa.Endurance.Scenarios;

/// <summary>Adds the steps with which a workflow touches the outside world.</summary>
/// <param name="order">The id of the order, which the workflow has to remember.</param>
internal sealed class EffectSteps<TRequest>(IWorkflowBuilder<TRequest> workflow, Uri effects, WorkflowValue<string> order)
{
    /// <summary>
    /// Sends <paramref name="content"/>, separated by commas, to the receiver from a background job. <paramref name="step"/> can
    /// read a value from the content, such as <c>pass-${args.pass}</c>.
    /// </summary>
    public SendHttpRequestCall Send(ISequenceBuilder sequence, string step, params (string Name, IWorkflowValue Value)[] content) =>
        sequence.SendHttpRequest(
            url: workflow.Expression<Uri>("JavaScript", $"`{effects}effects/${{args.order}}/{step}`", [("order", order), .. content]),
            method: "POST",
            content: workflow.Expression<string>("JavaScript", $"[{string.Join(", ", content.Select(item => $"args.{item.Name}"))}].join()", content));
}
