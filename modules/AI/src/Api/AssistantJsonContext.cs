using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.AI.Api.Bootstrap;
using Elsa.AI.Api.ClientInvocations;
using Elsa.AI.Api.Feedback;
using Elsa.AI.Api.Messages;
using Elsa.AI.Api.Proposals;
using Elsa.AI.Api.Sessions;
using Elsa.AI.Api.Turns;
using Elsa.AI.Core;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Feedback;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Elsa.Serialization.Core;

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
[JsonSerializable(typeof(AssistantCreateSessionRequest))]
[JsonSerializable(typeof(AssistantMessageRequest))]
[JsonSerializable(typeof(AssistantSessionAutonomyRequest))]
[JsonSerializable(typeof(AssistantFeedbackApiRequest))]
[JsonSerializable(typeof(AssistantProposalDecisionRequest))]
[JsonSerializable(typeof(AssistantClientAcknowledgement))]
[JsonSerializable(typeof(AssistantClientInvocationResolutionRequest))]
internal partial class AssistantJsonContext : JsonSerializerContext
{
    internal static AssistantJsonContext WireContext { get; } = new(CreateWireOptions());

    private static JsonSerializerOptions CreateWireOptions()
    {
        var options = JsonBaseline.CreateCopy();
        options.Converters.Add(new AssistantCamelCaseEnumConverter());
        StrictDateTimeConverters.Configure(options, apiMode: true);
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
internal partial class AssistantSseJsonContext : JsonSerializerContext
{
    internal static AssistantSseJsonContext WireContext { get; } = new(CreateWireOptions());

    private static JsonSerializerOptions CreateWireOptions()
    {
        var options = JsonBaseline.CreateCopy();
        options.Converters.Add(new AssistantCamelCaseEnumConverter());
        StrictDateTimeConverters.Configure(options, apiMode: true);
        return options;
    }
}
