using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.AI.Tests;

public sealed class AssistantHarnessTests
{
    [Fact]
    public async Task Read_only_tool_runs_when_invoked_as_an_ai_function()
    {
        using var fixture = await ContextAsync(AssistantPolicy.Default);
        var function = AssistantToolAIFunctions.Create(new EchoTool(), fixture.Context);

        Assert.Equal(DeterministicAssistantProvider.ReadOnlyToolName, function.Name);
        var result = await function.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["text"] = "hi" }));

        Assert.Contains("echo:hi", result?.ToString());
    }

    [Fact]
    public async Task Mutating_tool_invoked_as_ai_function_creates_a_proposal_and_signals_pending_approval()
    {
        AssistantActionProposal? surfaced = null;
        using var fixture = await ContextAsync(AssistantPolicy.Default, proposal => surfaced = proposal);
        var function = AssistantToolAIFunctions.Create(new ApplyChangeTool(), fixture.Context);

        var result = await function.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["change"] = "add" }));

        Assert.NotNull(surfaced);
        Assert.Contains("awaiting human approval", result?.ToString());
    }

    private static async Task<ToolFixture> ContextAsync(AssistantPolicy policy, Action<AssistantActionProposal>? onProposal = null)
    {
        var root = AssistantTestServices.Create(services =>
        {
            services.AddScoped<IAssistantTool, EchoTool>();
            services.AddScoped<IAssistantTool, ApplyChangeTool>();
        });
        var scope = root.CreateScope();
        var session = await scope.ServiceProvider.GetRequiredService<IAssistantSessionService>().CreateAsync(new(
            "tenant-1", "actor-1", "conversation-1", "test", "explain", null, policy, new Dictionary<string, string>()));
        return new(root, scope, new(session.Id, session.ActorId, [], policy, scope.ServiceProvider.GetRequiredService<IAssistantToolInvoker>(), onProposal)
        { TenantId = session.TenantId, TurnId = "turn-1" });
    }

    private sealed class ToolFixture(ServiceProvider root, IServiceScope scope, AssistantToolAIFunctionContext context) : IDisposable
    {
        public AssistantToolAIFunctionContext Context { get; } = context;
        public void Dispose() { scope.Dispose(); root.Dispose(); }
    }
}
