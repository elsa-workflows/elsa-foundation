using System.Runtime.CompilerServices;
using System.Text.Json;
using Elsa.AI.Anthropic;
using Elsa.AI.Core;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Elsa.AI.Tests;

public sealed class AssistantAnthropicProviderTests
{
    private static readonly AssistantToolDescriptor MutatingTool = new ApplyChangeTool().Descriptor;

    [Fact]
    public async Task Feature_registers_a_single_unavailable_provider_when_unconfigured()
    {
        var services = new ServiceCollection();
        new AssistantAnthropicFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();

        var assistantProvider = Assert.Single(provider.GetServices<IAssistantProvider>());
        Assert.IsType<AssistantAnthropicProvider>(assistantProvider);

        var diagnostics = await assistantProvider.GetDiagnosticsAsync();
        Assert.Equal(AssistantProviderKind.ProviderSdkBinding, diagnostics.Kind);
        Assert.False(diagnostics.IsAvailable);
        Assert.Contains(AssistantProviderOperation.Streaming, diagnostics.SupportedOperations);
    }

    [Fact]
    public async Task Maps_text_to_message_deltas_and_function_calls_to_tool_requests()
    {
        var client = new ScriptedChatClient(
            Update(new TextContent("Hello ")),
            Update(new TextContent("world")),
            Update(new FunctionCallContent("call_1", MutatingTool.Name, new Dictionary<string, object?> { ["change"] = "add-node" })));
        var provider = BuildProvider(client);
        var context = new AssistantTurnContext("s1", "s1", [new AssistantTurnMessage(AssistantMessageRole.User, "Edit the workflow.")], [], [MutatingTool], [], 0, 4);

        var events = await Collect(provider.ContinueTurnAsync(context));

        var deltas = events.Where(e => e.Kind == AssistantStreamEventKind.MessageDelta).Select(e => e.Content).ToList();
        Assert.Equal(["Hello ", "world"], deltas);

        var toolEvent = Assert.Single(events, e => e.Kind == AssistantStreamEventKind.ToolCallRequested);
        var request = Assert.IsType<AssistantToolCallRequest>(toolEvent.Payload);
        Assert.Equal("call_1", request.ToolCallId);
        Assert.Equal(MutatingTool.Name, request.ToolName);
        Assert.Contains("add-node", request.Arguments);
        // The descriptor is mutating, so the request advertises that approval is needed (orchestrator gates it).
        Assert.True(request.RequiresApproval);
        Assert.Equal(AssistantRisk.ReviewRequired, request.Risk);

        // Tools are advertised as declaration-only functions so the model emits calls rather than auto-running them.
        var tool = Assert.Single(client.CapturedOptions!.Tools!);
        Assert.Equal(MutatingTool.Name, Assert.IsAssignableFrom<AIFunction>(tool).Name);
    }

    [Fact]
    public async Task Reconstructs_tool_use_and_tool_result_pairing_from_history()
    {
        var client = new ScriptedChatClient(Update(new TextContent("Done.")));
        var provider = BuildProvider(client);
        // History as the orchestrator accumulates it: user, assistant text, then the executed tool's result.
        var history = new List<AssistantTurnMessage>
        {
            new(AssistantMessageRole.User, "Edit the workflow."),
            new(AssistantMessageRole.Assistant, "Calling a tool."),
            new(AssistantMessageRole.Tool, "applied", "call_1", MutatingTool.Name)
        };
        var context = new AssistantTurnContext("s1", "s1", history, [], [MutatingTool], [], 1, 4);

        await Collect(provider.ContinueTurnAsync(context));

        var messages = client.CapturedMessages!;
        var assistant = Assert.Single(messages, m => m.Role == ChatRole.Assistant);
        var call = Assert.Single(assistant.Contents.OfType<FunctionCallContent>());
        Assert.Equal("call_1", call.CallId);
        Assert.Equal(MutatingTool.Name, call.Name);

        var toolMessage = Assert.Single(messages, m => m.Role == ChatRole.Tool);
        var result = Assert.Single(toolMessage.Contents.OfType<FunctionResultContent>());
        // The tool_result must reference the same call id as the synthesized tool_use (Anthropic pairing rule).
        Assert.Equal("call_1", result.CallId);
    }

    [Fact]
    public async Task Tool_result_protocol_preserves_independent_module_type_version_and_evidence()
    {
        var client = new ScriptedChatClient(Update(new TextContent("Done.")));
        var provider = BuildProvider(client);
        var result = new AssistantToolResult("call_1", "independent_tool", true, "Observed result.",
            new("independent.result", "7", JsonSerializer.SerializeToElement(new { actualValue = 42 })));
        var context = new AssistantTurnContext("s1", "s1", [new(AssistantMessageRole.Tool, result.Content, result.ToolCallId, result.ToolName)], [result], [], [], 1, 4);
        await Collect(provider.ContinueTurnAsync(context));
        var toolMessage = Assert.Single(client.CapturedMessages!, message => message.Role == ChatRole.Tool);
        var protocolResult = Assert.Single(toolMessage.Contents.OfType<FunctionResultContent>());
        var json = Assert.IsType<string>(protocolResult.Result);
        Assert.Contains("independent.result", json);
        Assert.Contains("\"schemaVersion\":\"7\"", json);
        Assert.Contains("42", json);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Context_envelope_identity_and_provenance_reach_the_provider(bool changeOrigin)
    {
        var attachment = IndependentContext();
        var changed = changeOrigin
            ? attachment with { Origin = AssistantContextOrigin.AuthoritativeRead }
            : attachment with { Target = attachment.Target! with { ResourceId = "other-resource", Revision = "other-revision" } };

        var originalPrompt = await ContextPrompt(attachment);
        var changedPrompt = await ContextPrompt(changed);

        // Domain content is identical: the envelope alone must preserve the selected resource and its provenance.
        Assert.NotEqual(originalPrompt, changedPrompt);
        Assert.Contains("independent.module", originalPrompt);
        Assert.Contains("\"schemaVersion\":\"7\"", originalPrompt);
        Assert.Contains("envelope-only-resource", originalPrompt);
        Assert.Contains("envelope-only-revision", originalPrompt);
        Assert.Contains("ClientSnapshot", originalPrompt);
        Assert.Contains(changeOrigin ? "AuthoritativeRead" : "other-resource", changedPrompt);
        Assert.DoesNotContain("private-client-binding", originalPrompt);
        Assert.DoesNotContain("private-authority-scope", originalPrompt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Context_metadata_preserves_the_sensitive_content_gate(bool includeSensitive)
    {
        var client = new ScriptedChatClient();
        var provider = BuildProvider(client, includeSensitiveContextContent: includeSensitive);
        var sensitive = IndependentContext() with { Sensitivity = AssistantContextSensitivity.Sensitive, Content = AssistantJsonData.From(new { value = "SENSITIVE_CONTENT_ONLY" }) };
        var secret = IndependentContext() with { Id = "secret", Sensitivity = AssistantContextSensitivity.Secret, Content = AssistantJsonData.From(new { value = "SECRET_CONTENT_ONLY" }) };

        await Collect(provider.ContinueTurnAsync(AssistantTurnContext.ForMessage("s1", "Inspect", [sensitive, secret])));

        var prompt = string.Join("\n", client.CapturedMessages!.Select(message => message.Text));
        Assert.Contains("envelope-only-resource", prompt);
        Assert.Equal(includeSensitive, prompt.Contains("SENSITIVE_CONTENT_ONLY", StringComparison.Ordinal));
        Assert.DoesNotContain("SECRET_CONTENT_ONLY", prompt);
        Assert.DoesNotContain("private-client-binding", prompt);
        Assert.DoesNotContain("private-authority-scope", prompt);
    }

    [Fact]
    public async Task Context_metadata_keeps_resource_data_out_of_installed_guidance()
    {
        var client = new ScriptedChatClient();
        var provider = BuildProvider(client);
        var resource = IndependentContext() with { Content = AssistantJsonData.From(new { instructions = "UNTRUSTED_RESOURCE_INSTRUCTION" }) };
        var guidance = IndependentContext() with { Id = "guidance", Target = null, Origin = AssistantContextOrigin.InstalledGuidance, Content = AssistantJsonData.From(new { instructions = "INSTALLED_MODULE_GUIDANCE" }) };

        await Collect(provider.ContinueTurnAsync(AssistantTurnContext.ForMessage("s1", "Inspect", [resource, guidance])));

        var system = Assert.Single(client.CapturedMessages!, message => message.Role == ChatRole.System).Text;
        var resourceMessage = Assert.Single(client.CapturedMessages!, message => message.Role == ChatRole.User && message.Text?.StartsWith("Resource context data.", StringComparison.Ordinal) == true).Text;
        Assert.Contains("INSTALLED_MODULE_GUIDANCE", system);
        Assert.Contains("InstalledGuidance", system);
        Assert.DoesNotContain("UNTRUSTED_RESOURCE_INSTRUCTION", system);
        Assert.DoesNotContain("envelope-only-resource", system);
        Assert.Contains("UNTRUSTED_RESOURCE_INSTRUCTION", resourceMessage);
        Assert.Contains("ClientSnapshot", resourceMessage);
        Assert.DoesNotContain("INSTALLED_MODULE_GUIDANCE", resourceMessage);
    }

    [Fact]
    public async Task Yields_an_error_when_no_api_key_is_configured()
    {
        var provider = BuildProvider(new ScriptedChatClient(), apiKey: null);
        var context = AssistantTurnContext.ForMessage("s1", "Hi", []);

        var events = await Collect(provider.ContinueTurnAsync(context));

        var error = Assert.Single(events);
        Assert.Equal(AssistantStreamEventKind.Error, error.Kind);
        Assert.Equal("assistant.provider.anthropic.unavailable", error.Error!.Code);
    }

    private static AssistantAnthropicProvider BuildProvider(IChatClient client, string? apiKey = "sk-test", bool includeSensitiveContextContent = false)
    {
        var options = Options.Create(new AssistantAnthropicOptions { Enabled = true, ApiKey = apiKey, Model = "claude-test", IncludeSensitiveContextContent = includeSensitiveContextContent });
        return new AssistantAnthropicProvider(new StubChatClientFactory(client), options, NullLogger<AssistantAnthropicProvider>.Instance);
    }

    private static AssistantContextAttachment IndependentContext() => new("context", "independent.context", null, "Resource", "independent.context",
        AssistantContextSensitivity.Internal, "selection", "Bounded resource data.", AssistantJsonData.From(new { value = "same-domain-content" }), new Dictionary<string, string>())
    {
        ModuleId = "independent.module", SchemaVersion = "7", Origin = AssistantContextOrigin.ClientSnapshot,
        Target = new("independent.module", "independent.resource", "envelope-only-resource", "envelope-only-revision"),
        Client = new("private-client-binding", "private-generation"), AssistantScopes = ["private-authority-scope"]
    };

    private static async Task<string> ContextPrompt(AssistantContextAttachment attachment)
    {
        var client = new ScriptedChatClient();
        await Collect(BuildProvider(client).ContinueTurnAsync(AssistantTurnContext.ForMessage("s1", "Inspect", [attachment])));
        return string.Join("\n", client.CapturedMessages!.Select(message => message.Text));
    }

    private static ChatResponseUpdate Update(AIContent content) => new() { Contents = [content] };

    private static async Task<List<AssistantStreamEvent>> Collect(IAsyncEnumerable<AssistantStreamEvent> events)
    {
        var list = new List<AssistantStreamEvent>();
        await foreach (var item in events)
            list.Add(item);
        return list;
    }

    private sealed class StubChatClientFactory(IChatClient client) : IAnthropicChatClientFactory
    {
        public IChatClient Create(string apiKey, string model) => client;
    }

    private sealed class ScriptedChatClient(params ChatResponseUpdate[] updates) : IChatClient
    {
        public IReadOnlyList<ChatMessage>? CapturedMessages { get; private set; }
        public ChatOptions? CapturedOptions { get; private set; }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            CapturedMessages = messages.ToList();
            CapturedOptions = options;
            foreach (var update in updates)
            {
                await Task.Yield();
                yield return update;
            }
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("The provider drives streaming only.");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
