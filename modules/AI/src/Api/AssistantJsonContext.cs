using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.AI.Core;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Feedback;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;

namespace Elsa.AI.Api;

internal sealed class AssistantCamelCaseEnumConverter : JsonStringEnumConverter
{
    public AssistantCamelCaseEnumConverter() : base(JsonNamingPolicy.CamelCase) { }
}

[JsonSourceGenerationOptions(Converters = [typeof(AssistantCamelCaseEnumConverter)], GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(AssistantApiResponse<AssistantBootstrapResponse>))]
[JsonSerializable(typeof(AssistantApiResponse<AssistantCreateSessionResponse>))]
[JsonSerializable(typeof(AssistantApiResponse<AssistantSessionDetailsResponse>))]
[JsonSerializable(typeof(AssistantApiResponse<AssistantSessionPolicyResponse>))]
[JsonSerializable(typeof(AssistantApiResponse<AssistantMessageAcceptedResponse>))]
[JsonSerializable(typeof(AssistantApiResponse<AssistantTurnCancelResponse>))]
[JsonSerializable(typeof(AssistantApiResponse<AssistantFeedback>))]
[JsonSerializable(typeof(AssistantApiResponse<AssistantActionProposal>))]
[JsonSerializable(typeof(AssistantApiResponse<AssistantProposalExecutionResult>))]
[JsonSerializable(typeof(AssistantApiResponse<IReadOnlyCollection<AssistantAuditEvent>>))]
[JsonSerializable(typeof(AssistantApiResponse<AssistantSessionListResponse>))]
[JsonSerializable(typeof(AssistantApiResponse<IReadOnlyCollection<AssistantActionProposal>>))]
[JsonSerializable(typeof(AssistantApiResponse<AssistantMessageViewModelResponse>))]
[JsonSerializable(typeof(AssistantBindingErrorResponse))]
[JsonSerializable(typeof(AssistantCreateSessionRequest))]
[JsonSerializable(typeof(AssistantMessageRequest))]
[JsonSerializable(typeof(AssistantSessionAutonomyRequest))]
[JsonSerializable(typeof(AssistantTurnCancelRequest))]
[JsonSerializable(typeof(AssistantFeedbackApiRequest))]
[JsonSerializable(typeof(AssistantProposalDecisionRequest))]
[JsonSerializable(typeof(AssistantClientAcknowledgement))]
[JsonSerializable(typeof(AssistantAuditQueryRequest))]
[JsonSerializable(typeof(AssistantSessionListQueryRequest))]
[JsonSerializable(typeof(AssistantClientInvocationResolutionRequest))]
public partial class AssistantJsonContext : JsonSerializerContext
{
    internal static AssistantJsonContext WireContext { get; } = new(CreateWireOptions());

    private static System.Text.Json.JsonSerializerOptions CreateWireOptions()
    {
        var options = Elsa.Serialization.Core.JsonBaseline.CreateCopy();
        options.Converters.Add(new AssistantCamelCaseEnumConverter());
        Elsa.Serialization.Core.StrictDateTimeConverters.Configure(options, apiMode: true);
        return options;
    }

}

[JsonSourceGenerationOptions(Converters = [typeof(AssistantCamelCaseEnumConverter)], GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(AssistantStreamEvent))]
[JsonSerializable(typeof(AssistantContextContribution))]
[JsonSerializable(typeof(AssistantActionProposal))]
[JsonSerializable(typeof(AssistantToolResult))]
[JsonSerializable(typeof(AssistantPayload))]
[JsonSerializable(typeof(AssistantEffectReceipt))]
[JsonSerializable(typeof(AssistantPreparedToolInvocation))]
[JsonSerializable(typeof(AssistantTurnStarted))]
[JsonSerializable(typeof(AssistantStepDescriptor))]
[JsonSerializable(typeof(AssistantToolCallRequest))]
[JsonSerializable(typeof(AssistantToolCallOutcome))]
[JsonSerializable(typeof(AssistantPlanUpdate))]
[JsonSerializable(typeof(AssistantProviderNotice))]
public partial class AssistantSseJsonContext : JsonSerializerContext
{
    internal static AssistantSseJsonContext WireContext { get; } = new(CreateWireOptions());

    private static System.Text.Json.JsonSerializerOptions CreateWireOptions()
    {
        var options = Elsa.Serialization.Core.JsonBaseline.CreateCopy();
        options.Converters.Add(new AssistantCamelCaseEnumConverter());
        Elsa.Serialization.Core.StrictDateTimeConverters.Configure(options, apiMode: true);
        return options;
    }

}
