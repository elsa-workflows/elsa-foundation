using Elsa.AI.Api;
using Elsa.AI.Core;
using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;

namespace Elsa.AI.Tests;

/// <summary>Clients compare these names, so renaming a member of one of the types must not change them unnoticed.</summary>
public sealed class AssistantWireNamesTests
{
    [Theory]
    [InlineData(typeof(AssistantAutonomyMode), "manual auto-read-only full-auto")]
    [InlineData(typeof(AssistantCapabilityKind), "answer context prompt-starter proposal action")]
    [InlineData(typeof(AssistantRisk), "read-only review-required destructive admin")]
    [InlineData(typeof(AssistantProviderKind), "provider-sdk-binding assistant-harness-provider")]
    [InlineData(typeof(AssistantProviderOperation), "chat streaming tool-approval run-status artifacts skills memory file-upload")]
    [InlineData(typeof(AssistantProviderRiskProfile), "read-only review-required sandboxed-execution privileged-execution")]
    [InlineData(typeof(AssistantContextSensitivity), "public internal sensitive secret-redacted secret-redacted")]
    [InlineData(typeof(AssistantSessionStatus), "active completed cancelled failed expired")]
    [InlineData(typeof(AssistantMessageStatus), "pending streaming completed failed cancelled")]
    [InlineData(typeof(AssistantMessageRole), "user assistant system tool progress error")]
    [InlineData(typeof(AssistantActionProposalStatus), "draft awaiting-approval approved denied edited expired executed failed cancelled executing awaiting-client uncertain")]
    public void The_names_clients_see_stay_the_same(Type type, string names) =>
        Assert.Equal(names.Split(' '), Enum.GetValuesAsUnderlyingType(type).Cast<object>().Select(x => ((Enum)Enum.ToObject(type, x)).ToWireName()));
}
