using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Sessions;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.AI.Tests;

public sealed class AssistantSessionIdentityTests
{
    [Fact]
    public async Task A_case_variant_session_cannot_read_its_session_messages_or_context()
    {
        using var root = AssistantTestServices.Create();
        using var scope = root.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
        var session = await CreateSessionAsync(sessions);
        var message = await sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.Assistant, "Retained answer", AssistantMessageStatus.Completed, null, [], []));
        await sessions.AddContextAsync(session.Id, [Context("ContextA")]);
        var alias = SwapCase(session.Id);
        Assert.NotEqual(session.Id, alias);

        Assert.Null(await sessions.FindAsync(alias));
        Assert.Empty(await sessions.ListMessagesAsync(alias));
        Assert.Null(await sessions.FindLatestMessageAsync(alias));
        Assert.Null(await sessions.FindMessageAsync(alias, message.Id));
        Assert.Empty(await sessions.ListContextAsync(alias));
        Assert.Equal(session, await sessions.FindAsync(session.Id));
        Assert.Equal(message, Assert.Single(await sessions.ListMessagesAsync(session.Id)));
        Assert.Equal("ContextA", Assert.Single(await sessions.ListContextAsync(session.Id)).Id);
    }

    [Fact]
    public async Task A_case_variant_session_cannot_append_input_context_or_change_message_status()
    {
        using var root = AssistantTestServices.Create();
        using var scope = root.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
        var session = await CreateSessionAsync(sessions);
        var message = await sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.Assistant, "Retained answer", AssistantMessageStatus.Completed, null, [], []));
        await sessions.AddContextAsync(session.Id, [Context("original")]);
        var alias = SwapCase(session.Id);
        Assert.NotEqual(session.Id, alias);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sessions.AddMessageAsync(alias,
            new(AssistantMessageRole.User, "Wrong-case input", AssistantMessageStatus.Pending, null, [], [])));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sessions.AddContextAsync(alias, [Context("unexpected")]));
        await sessions.SetMessageStatusAsync(alias, message.Id, AssistantMessageStatus.Cancelled);

        Assert.Equal(message, Assert.Single(await sessions.ListMessagesAsync(session.Id)));
        Assert.Equal("original", Assert.Single(await sessions.ListContextAsync(session.Id)).Id);
    }

    [Fact]
    public async Task Message_lookup_requires_its_exact_opaque_identity()
    {
        using var root = AssistantTestServices.Create();
        using var scope = root.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
        var session = await CreateSessionAsync(sessions);
        var message = await sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.Assistant, "Retained answer", AssistantMessageStatus.Completed, null, [], []));
        var alias = SwapCase(message.Id);
        Assert.NotEqual(message.Id, alias);

        Assert.Null(await sessions.FindMessageAsync(session.Id, alias));
        await sessions.SetMessageStatusAsync(session.Id, alias, AssistantMessageStatus.Cancelled);
        Assert.Equal(message, await sessions.FindMessageAsync(session.Id, message.Id));
    }

    [Fact]
    public async Task Context_deduplication_keeps_distinct_case_sensitive_identities()
    {
        using var root = AssistantTestServices.Create();
        using var scope = root.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
        var session = await CreateSessionAsync(sessions);
        await sessions.AddContextAsync(session.Id, [Context("ContextA")]);

        await sessions.AddContextAsync(session.Id, [Context("contexta"), Context("ContextA")]);

        var retained = await sessions.ListContextAsync(session.Id);
        Assert.Equal(2, retained.Count);
        Assert.Contains(retained, x => x.Id == "ContextA");
        Assert.Contains(retained, x => x.Id == "contexta");
    }

    [Fact]
    public async Task Audit_filtering_keeps_distinct_opaque_session_identities_separate()
    {
        using var root = AssistantTestServices.Create();
        using var scope = root.CreateScope();
        var sink = scope.ServiceProvider.GetRequiredService<IAssistantAuditSink>();
        var reader = scope.ServiceProvider.GetRequiredService<IAssistantAuditReader>();
        var now = DateTimeOffset.UtcNow;
        var first = new AssistantAuditEvent("audit-A", AssistantAuditEventKind.SessionCreated, "SessionA", "actor-1", "First session", now, new Dictionary<string, string>());
        var second = first with { Id = "audit-a", SessionId = "sessiona", Summary = "Second session" };
        await sink.EmitAsync(first);
        await sink.EmitAsync(second);

        Assert.Equal(first, Assert.Single(await reader.ListAsync("SessionA")));
        Assert.Equal(second, Assert.Single(await reader.ListAsync("sessiona")));
        Assert.Empty(await reader.ListAsync("SESSIONA"));
    }

    private static Task<AssistantSession> CreateSessionAsync(IAssistantSessionService sessions)
        => sessions.CreateAsync(new("tenant-1", "actor-1", "conversation-1", "test-provider", "explain", "Identity test", AssistantPolicy.Default, new Dictionary<string, string>()));

    private static AssistantContextAttachment Context(string id)
        => new(id, "test", "resource-1", "Resource", "test.resource", AssistantContextSensitivity.Internal, "selection", "Owned test context", null, new Dictionary<string, string>());

    private static string SwapCase(string value)
        => new(value.Select(x => char.IsUpper(x) ? char.ToLowerInvariant(x) : char.ToUpperInvariant(x)).ToArray());
}
