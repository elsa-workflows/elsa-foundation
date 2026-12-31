using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Elsa.AI.Api;
using Elsa.AI.Api.Messages;
using Elsa.Api.AspNetCore;
using Elsa.Testing;
using Elsa.AI.Core;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.AI.Tests;

/// <summary>
/// HTTP behavior of the preview (#3440, T009) autonomy update and policy readback. Requests run
/// through the mapped endpoint delegates and the real default owner, each in its own request scope.
/// </summary>
public sealed class AssistantSessionAutonomyApiTests
{
    // Supply every pinned member explicitly: the source-generated wire reader can assign null to omitted
    // init-only members instead of retaining their CLR initializer. The raw selection remains caller data.
    [Theory]
    [InlineData("""{"OwnerKey":"René","n":9007199254740993,"rows":[1,null]}""", "BA4D2C350D280329FC304200E919AA51A86ACA57F688B28CADA2AEF75A48FFBE")]
    [InlineData(""" { "rows": [1e0,null], "n":9007199254740993.0,"OwnerKey":"Ren\u00e9" } """, "BA4D2C350D280329FC304200E919AA51A86ACA57F688B28CADA2AEF75A48FFBE")]
    [InlineData("""{"OwnerKey":"René","n":9007199254740993}""", "C99170E843DDEFB4C0DD52EA1C6C49C9B81D9154A146034C1C67D0B923AA4FD3")]
    [InlineData("""{"OwnerKey":"René","n":9007199254740993,"rows":null}""", "B0086CA76C41C509DD09F478D9E959F99D2226F95C77695D2A44C5B16D658CF7")]
    [InlineData("""{"OwnerKey":"René","n":9007199254740993,"rows":[null,1]}""", "7439C596B0B1817AF6F76417A4A9F816E78C8657CB753DBF15D27BFF1F9F9C9F")]
    [InlineData("""{"OwnerKey":"René","n":9007199254740992,"rows":[1,null]}""", "6DF849F0E5086C3E7DFEC3819746052406DE4570621AB2DBB885D87331133637")]
    public async Task Actual_post_owner_pins_delivery_fingerprint_for_carried_selection(string raw, string expected)
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync();
        var request = "{\"sessionId\":\"\",\"message\":\"\",\"content\":\"hello\",\"role\":\"user\",\"mode\":\"explain\","
            + "\"contextAttachmentIds\":[],\"contextAttachments\":[],\"capabilityId\":null,\"requestedCapabilities\":[],"
            + "\"requestId\":\"hash-r1\",\"source\":null,\"promptMode\":null,"
            + "\"activeSurface\":{\"route\":\"/\",\"resourceType\":null,\"resourceId\":null,\"selection\":" + raw + "}}";
        var admitted = JsonSerializer.Deserialize(request, WireContext.AssistantMessageRequest);
        Assert.NotNull(admitted);
        using var projection = JsonDocument.Parse(request);
        Assert.True(Elsa.Serialization.Core.JsonCanonicalForm.Equals(projection.RootElement, Elsa.Serialization.Core.JsonHashInput.SerializeToElement(admitted)),
            "Assistant golden input must match the actual wire-reader projection before exercising the shipping hash owner.");
        var (status, _) = await fixture.SendRawAsync("PostMessage", request, session.Id);
        Assert.True(status == 200, "Assistant golden prompt admission: First-stable hash freeze requires an explicit identity/migration decision.");
        var messages = (await fixture.Sessions.ListMessagesAsync(session.Id)).Where(item => item.Role == AssistantMessageRole.User).ToArray();
        Assert.True(messages.Length == 1, "Assistant golden prompt count: First-stable hash freeze requires an explicit identity/migration decision.");
        var message = messages[0];
        Assert.True(message.DeliveryFingerprint == expected,
            $"Assistant post selection: First-stable hash freeze requires an explicit identity/migration decision. Expected {expected}; actual {message.DeliveryFingerprint}");
        var (duplicate, _) = await fixture.SendRawAsync("PostMessage", request, session.Id);
        Assert.True(duplicate == 200, "Assistant golden prompt replay: First-stable hash freeze requires an explicit identity/migration decision.");
        Assert.True((await fixture.Sessions.ListMessagesAsync(session.Id)).Count(item => item.Role == AssistantMessageRole.User) == 1,
            "Assistant golden prompt replay count: First-stable hash freeze requires an explicit identity/migration decision.");
    }

    [Fact]
    public async Task A_member_the_client_leaves_out_counts_as_null_in_the_delivery_fingerprint()
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync();

        var (first, _) = await fixture.SendRawAsync("PostMessage", """{"content":"hello","requestId":"r-1"}""", session.Id);
        var (repeated, _) = await fixture.SendRawAsync("PostMessage",
            """{"sessionId":null,"message":null,"content":"hello","role":null,"mode":null,"contextAttachmentIds":null,"contextAttachments":null,"requestedCapabilities":null,"requestId":"r-1"}""", session.Id);

        Assert.Equal((200, 200), (first, repeated));
    }

    private static AssistantJsonContext WireContext => AssistantJsonContext.WireContext;
    private const string Actor = "actor-1";
    private const string Tenant = "tenant-1";

    [Fact]
    public async Task Create_session_returns_the_owner_policy_with_its_ceiling_allowed_modes_and_revision()
    {
        using var fixture = new Fixture();

        var (status, body) = await fixture.SendAsync("CreateSession", new { autonomyMode = "manual", conversationId = "c-1" });

        Assert.Equal(200, status);
        var data = body.RootElement.GetProperty("data");
        AssertPolicy(data.GetProperty("policy"), "manual", 1);
        var sessionId = data.GetProperty("sessionId").GetString()!;
        Assert.Equal(AssistantAutonomyMode.Manual, (await fixture.FindAsync(sessionId)).Policy.AutonomyMode);
    }

    [Fact]
    public async Task An_update_changes_autonomy_in_both_directions_and_session_detail_reads_it_back()
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync();

        var (raised, raisedBody) = await fixture.ChangeAsync(session.Id, new { autonomyMode = "full-auto", expectedRevision = 1 });
        Assert.Equal(200, raised);
        Assert.Equal(JsonValueKind.Null, raisedBody.RootElement.GetProperty("error").ValueKind);
        AssertPolicy(raisedBody.RootElement.GetProperty("data"), "full-auto", 2);
        AssertPolicy((await fixture.DetailAsync(session.Id)).GetProperty("policy"), "full-auto", 2);

        var (lowered, loweredBody) = await fixture.ChangeAsync(session.Id, new { autonomyMode = "manual", expectedRevision = 2 });
        Assert.Equal(200, lowered);
        AssertPolicy(loweredBody.RootElement.GetProperty("data"), "manual", 3);
        AssertPolicy((await fixture.DetailAsync(session.Id)).GetProperty("policy"), "manual", 3);

        var stored = await fixture.FindAsync(session.Id);
        Assert.Equal(AssistantAutonomyMode.Manual, stored.Policy.AutonomyMode);
        Assert.Equal(3, stored.PolicyRevision);
    }

    [Fact]
    public async Task A_requested_mode_is_clamped_to_the_session_ceiling()
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync(AssistantPolicy.Default with
        { AutonomyMode = AssistantAutonomyMode.Manual, MaxAutonomyMode = AssistantAutonomyMode.AutoReadOnly });

        var (status, body) = await fixture.ChangeAsync(session.Id, new { autonomyMode = "full-auto", expectedRevision = 1 });

        Assert.Equal(200, status);
        var data = body.RootElement.GetProperty("data");
        Assert.Equal("auto-read-only", data.GetProperty("autonomyMode").GetString());
        Assert.Equal("auto-read-only", data.GetProperty("maxAutonomyMode").GetString());
        Assert.Equal(["manual", "auto-read-only"], data.GetProperty("allowedAutonomyModes").EnumerateArray().Select(x => x.GetString()!).ToArray());
        Assert.Equal(2, data.GetProperty("revision").GetInt64());
    }

    [Fact]
    public async Task An_unchanged_idle_request_acknowledges_the_current_revision()
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync();

        var (status, body) = await fixture.ChangeAsync(session.Id, new { autonomyMode = "auto-read-only", expectedRevision = 1 });

        Assert.Equal(200, status);
        AssertPolicy(body.RootElement.GetProperty("data"), "auto-read-only", 1);
        Assert.Equal(1, (await fixture.FindAsync(session.Id)).PolicyRevision);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"expectedRevision\":1}")]
    [InlineData("{\"autonomyMode\":\"full-auto\"}")]
    [InlineData("{\"autonomyMode\":null,\"expectedRevision\":1}")]
    [InlineData("{\"autonomyMode\":\"turbo\",\"expectedRevision\":1}")]
    [InlineData("{\"autonomyMode\":\"\",\"expectedRevision\":1}")]
    [InlineData("{\"autonomyMode\":\"FullAuto\",\"expectedRevision\":1}")]
    public async Task A_missing_or_undefined_member_is_invalid_without_state_change(string json)
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync();

        var (status, body) = await fixture.SendRawAsync("ChangeAutonomy", json, session.Id);

        AssertFailure(status, body, 400, "assistant.session.autonomy_invalid");
        await AssertUnchangedAsync(fixture, session.Id);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("\"full-auto\"")]
    [InlineData("{\"autonomyMode\":2,\"expectedRevision\":1}")]
    [InlineData("{\"autonomyMode\":\"full-auto\",\"expectedRevision\":\"one\"}")]
    [InlineData("{\"autonomyMode\":\"full-auto\",\"expectedRevision\":1.5}")]
    public async Task An_unreadable_body_is_a_bad_request_without_state_change(string json)
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync();

        var (status, body) = await fixture.SendRawAsync("ChangeAutonomy", json, session.Id);

        Assert.Equal(400, status);
        Assert.NotEmpty(body.RootElement.GetProperty("errors").EnumerateObject());
        await AssertUnchangedAsync(fixture, session.Id);
    }

    [Fact]
    public async Task A_missing_session_is_not_found_without_state_change()
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync();

        var (status, body) = await fixture.SendAsync("ChangeAutonomy", new { autonomyMode = "full-auto", expectedRevision = 1 }, "missing");

        AssertFailure(status, body, 404, "assistant.session.not_found");
        await AssertUnchangedAsync(fixture, session.Id);
    }

    [Theory]
    [InlineData("actor-2", Tenant)]
    [InlineData(Actor, "tenant-2")]
    [InlineData(null, null)]
    public async Task A_foreign_session_is_refused_by_the_shared_session_authorization_without_state_change(string? actor, string? tenant)
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync();

        var (status, body) = await fixture.SendAsync("ChangeAutonomy", new { autonomyMode = "full-auto", expectedRevision = 1 },
            session.Id, Principal(actor, tenant));

        // Same status and code as every other session-scoped route.
        AssertFailure(status, body, 403, "assistant.session.forbidden");
        var (detailStatus, detailBody) = await fixture.SendRawAsync("GetSession", null, session.Id, Principal(actor, tenant));
        AssertFailure(detailStatus, detailBody, 403, "assistant.session.forbidden");
        await AssertUnchangedAsync(fixture, session.Id);
    }

    [Fact]
    public async Task Request_metadata_cannot_select_another_owner()
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync();

        var (status, body) = await fixture.SendAsync("ChangeAutonomy",
            new { autonomyMode = "full-auto", expectedRevision = 1, actorId = Actor, tenantId = Tenant, sessionId = session.Id },
            session.Id, Principal("actor-2", "tenant-2"));

        AssertFailure(status, body, 403, "assistant.session.forbidden");
        await AssertUnchangedAsync(fixture, session.Id);
    }

    [Fact]
    public async Task An_old_request_after_a_newer_update_is_stale_and_cannot_overwrite_it()
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync();
        Assert.Equal(200, (await fixture.ChangeAsync(session.Id, new { autonomyMode = "manual", expectedRevision = 1 })).Status);

        foreach (var mode in new[] { "full-auto", "manual" })
        {
            var (status, body) = await fixture.ChangeAsync(session.Id, new { autonomyMode = mode, expectedRevision = 1 });
            AssertFailure(status, body, 409, "assistant.session.policy_stale");
        }

        AssertPolicy((await fixture.DetailAsync(session.Id)).GetProperty("policy"), "manual", 2);
    }

    [Fact]
    public async Task A_pending_prompt_makes_the_session_busy_until_it_is_terminal()
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync();
        var (posted, postedBody) = await fixture.SendAsync("PostMessage", new { content = "hello", requestId = "r-1" }, session.Id);
        Assert.Equal(200, posted);
        var messageId = postedBody.RootElement.GetProperty("data").GetProperty("message").GetProperty("id").GetString()!;

        var (status, body) = await fixture.ChangeAsync(session.Id, new { autonomyMode = "full-auto", expectedRevision = 1 });
        AssertFailure(status, body, 409, "assistant.session.busy");
        await AssertUnchangedAsync(fixture, session.Id);

        await fixture.Sessions.SetMessageStatusAsync(session.Id, messageId, AssistantMessageStatus.Cancelled);
        Assert.Equal(200, (await fixture.ChangeAsync(session.Id, new { autonomyMode = "full-auto", expectedRevision = 1 })).Status);
    }

    [Fact]
    public async Task An_active_turn_makes_the_session_busy_until_its_foreground_claim_is_released()
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync();
        var owner = (InMemoryAssistantSessionService)fixture.Sessions;
        // The orchestrator holds exactly this claim from before it reads policy until Unregister completes.
        var foreground = (await owner.AcquireAsync(session.Id, AssistantSessionClaimKind.Foreground))!;

        var (status, body) = await fixture.ChangeAsync(session.Id, new { autonomyMode = "manual", expectedRevision = 1 });
        AssertFailure(status, body, 409, "assistant.session.busy");
        await AssertUnchangedAsync(fixture, session.Id);

        owner.Release(foreground);
        Assert.Equal(200, (await fixture.ChangeAsync(session.Id, new { autonomyMode = "manual", expectedRevision = 1 })).Status);
    }

    [Fact]
    public async Task A_closed_or_expired_session_refuses_the_update()
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync();
        fixture.Clock.Advance(TimeSpan.FromHours(9));

        var (status, body) = await fixture.ChangeAsync(session.Id, new { autonomyMode = "full-auto", expectedRevision = 1 });

        AssertFailure(status, body, 409, "assistant.session.closed");
        await AssertUnchangedAsync(fixture, session.Id);
    }

    [Fact]
    public async Task A_forwarding_participant_replacement_is_unsupported_and_policy_readback_is_absent()
    {
        using var fixture = new Fixture(services => services.Replace(ServiceDescriptor.Scoped<IAssistantProposalService>(sp =>
            new ForwardingProposals(ActivatorUtilities.CreateInstance<InMemoryAssistantProposalService>(sp)))));

        var (created, createdBody) = await fixture.SendAsync("CreateSession", new { conversationId = "c-1" });
        Assert.Equal(200, created);
        var createdData = createdBody.RootElement.GetProperty("data");
        Assert.False(createdData.TryGetProperty("policy", out _));
        var sessionId = createdData.GetProperty("sessionId").GetString()!;

        var (status, body) = await fixture.ChangeAsync(sessionId, new { autonomyMode = "full-auto", expectedRevision = 1 });

        AssertFailure(status, body, 409, "assistant.session.autonomy_unsupported");
        await AssertUnchangedAsync(fixture, sessionId);
        Assert.False((await fixture.DetailAsync(sessionId)).TryGetProperty("policy", out _));
    }

    [Fact]
    public async Task A_prompt_that_loses_to_a_policy_change_is_refused_and_a_retry_is_attributed_to_the_new_revision()
    {
        var source = new PolicyChangingSource();
        using var fixture = new Fixture(services => services.AddScoped<IAssistantContextProvider>(sp =>
        {
            source.Policies = sp.GetRequiredService<IAssistantSessionPolicyService>();
            return source;
        }));
        var session = await fixture.CreateAsync();
        source.ChangeOnce = session;

        var (refused, refusedBody) = await fixture.SendAsync("PostMessage", new { content = "hello", requestId = "r-1" }, session.Id);

        AssertFailure(refused, refusedBody, 409, "assistant.message.policy_changed");
        Assert.Empty(await fixture.Sessions.ListMessagesAsync(session.Id));
        AssertPolicy((await fixture.DetailAsync(session.Id)).GetProperty("policy"), "full-auto", 2);

        var (accepted, acceptedBody) = await fixture.SendAsync("PostMessage", new { content = "hello", requestId = "r-1" }, session.Id);
        Assert.Equal(200, accepted);
        var acceptedPolicy = acceptedBody.RootElement.GetProperty("data").GetProperty("message").GetProperty("acceptedPolicy");
        Assert.Equal(2, acceptedPolicy.GetProperty("revision").GetInt64());
        var message = Assert.Single((await fixture.DetailAsync(session.Id)).GetProperty("messages").EnumerateArray());
        Assert.Equal(2, message.GetProperty("acceptedPolicyRevision").GetInt64());
    }

    [Fact]
    public async Task Session_detail_attributes_each_message_to_its_accepted_revision_after_later_changes()
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync();
        var first = await fixture.Sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "first", AssistantMessageStatus.Pending, null, [], []));
        await fixture.Sessions.SetMessageStatusAsync(session.Id, first.Id, AssistantMessageStatus.Completed);
        Assert.Equal(200, (await fixture.ChangeAsync(session.Id, new { autonomyMode = "manual", expectedRevision = 1 })).Status);
        await fixture.Sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "second", AssistantMessageStatus.Completed, null, [], []));

        var messages = (await fixture.DetailAsync(session.Id)).GetProperty("messages").EnumerateArray().ToArray();

        Assert.Equal([1L, 2L], messages.Select(x => x.GetProperty("acceptedPolicyRevision").GetInt64()).ToArray());
        Assert.Equal(["first", "second"], messages.Select(x => x.GetProperty("content").GetString()!).ToArray());
    }

    /// <summary>
    /// #3441: a reopened session names the mode that admitted each message from the owner's record, not from whatever
    /// mode the client last saw under the same revision number (revisions are per session).
    /// </summary>
    [Fact]
    public async Task Session_detail_names_the_public_policy_each_message_was_accepted_under()
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync(PrivatePolicy);
        await fixture.Sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "first", AssistantMessageStatus.Completed, null, [], []));
        Assert.Equal(200, (await fixture.ChangeAsync(session.Id, new { autonomyMode = "auto-read-only", expectedRevision = 1 })).Status);
        await fixture.Sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "second", AssistantMessageStatus.Completed, null, [], []));
        var (status, body) = await fixture.SendRawResponseAsync("GetSession", null, session.Id);

        Assert.Equal(200, status);
        using var document = JsonDocument.Parse(body);
        var accepted = document.RootElement.GetProperty("data").GetProperty("messages").EnumerateArray().Select(x => x.GetProperty("acceptedPolicy")).ToArray();
        Assert.Equal(["manual", "auto-read-only"], accepted.Select(x => x.GetProperty("autonomyMode").GetString()!).ToArray());
        Assert.Equal([1L, 2L], accepted.Select(x => x.GetProperty("revision").GetInt64()).ToArray());
        Assert.All(accepted, x => Assert.Equal(["allowedAutonomyModes", "autonomyMode", "maxAutonomyMode", "revision"],
            x.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray()));
        AssertNoPrivatePolicy(body);
    }

    [Fact]
    public async Task Accepted_prompt_detail_and_stream_disclose_only_the_public_session_policy()
    {
        // data-model.md: the client receives the effective mode, allowed modes/ceiling and an opaque revision,
        // never internal denied-capability lists or unrelated private policy data.
        using var fixture = new Fixture();
        var session = await fixture.CreateAsync(PrivatePolicy);

        var (accepted, acceptedBody) = await fixture.SendRawResponseAsync("PostMessage", JsonSerializer.Serialize(new { content = "hello", requestId = "r-1" }), session.Id);
        var (duplicate, duplicateBody) = await fixture.SendRawResponseAsync("PostMessage", JsonSerializer.Serialize(new { content = "hello", requestId = "r-1" }), session.Id);
        var stream = await fixture.StreamAsync(session.Id);
        var (detail, detailBody) = await fixture.SendRawResponseAsync("GetSession", null, session.Id);

        Assert.Equal([200, 200, 200], new[] { accepted, duplicate, detail });
        foreach (var json in new[] { acceptedBody, duplicateBody })
        {
            using var document = JsonDocument.Parse(json);
            var acceptedPolicy = document.RootElement.GetProperty("data").GetProperty("message").GetProperty("acceptedPolicy");
            Assert.Equal(["allowedAutonomyModes", "autonomyMode", "maxAutonomyMode", "revision"],
                acceptedPolicy.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal("manual", acceptedPolicy.GetProperty("autonomyMode").GetString());
            Assert.Equal("auto-read-only", acceptedPolicy.GetProperty("maxAutonomyMode").GetString());
            Assert.Equal(["manual", "auto-read-only"], acceptedPolicy.GetProperty("allowedAutonomyModes").EnumerateArray().Select(x => x.GetString()!).ToArray());
            Assert.Equal(1, acceptedPolicy.GetProperty("revision").GetInt64());
        }
        Assert.Contains("data: ", stream);
        foreach (var json in new[] { acceptedBody, duplicateBody, stream, detailBody })
            AssertNoPrivatePolicy(json);
        // The owner keeps the whole frozen policy for server-side attribution.
        Assert.Equal(["secret.capability"], Assert.Single(await fixture.Sessions.ListMessagesAsync(session.Id), x => x.Role == AssistantMessageRole.User).AcceptedPolicy!.Policy.DeniedCapabilityIds);
    }

    [Fact]
    public void The_accepted_message_projection_keeps_every_other_message_field_unchanged()
    {
        var now = new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero);
        var attachment = new AssistantContextAttachment("ctx-1", "source", "source-1", "Label", "text/plain", AssistantContextSensitivity.Internal,
            "selection", "summary", AssistantJsonData.From("content"), new Dictionary<string, string> { ["k"] = "v" }) { ModuleId = "module" };
        var result = new AssistantToolResult("call-1", "echo", true, "ok");
        var message = new AssistantMessage("m-1", "s-1", AssistantMessageRole.User, "hello", AssistantMessageStatus.Pending, "cap-1", now, now.AddMinutes(1),
            new AssistantError("code", "message", 409), ["ctx-1"], ["p-1"], [attachment])
        {
            RequestId = "r-1",
            Source = new("module", "action", "label"),
            Client = new("client", "generation"),
            PromptMode = "build",
            DeliveryFingerprint = "ABC",
            ToolResults = [result],
            HasDisclosureProvenance = true,
            DisclosureHistory = [new([attachment], [result])],
            AcceptedPolicy = new(PrivatePolicy, 7)
        };
        var domainOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

        var domain = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(message, domainOptions))!.AsObject();
        var response = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(
            AssistantApiResponse.Success(AssistantMessageAcceptedResponse.From(new(message, []))),
            WireContext.AssistantApiResponseAssistantMessageAcceptedResponse))!["data"]!["message"]!.AsObject();

        Assert.Equal(domain.Select(x => x.Key).ToArray(), response.Select(x => x.Key).ToArray());
        domain.Remove("acceptedPolicy");
        response.Remove("acceptedPolicy");
        Assert.Equal(domain.ToJsonString(), response.ToJsonString());
    }

    [Fact]
    public void An_accepted_message_without_owner_attribution_serializes_a_null_accepted_policy()
    {
        var message = new AssistantMessage("m", "s", AssistantMessageRole.User, "c", AssistantMessageStatus.Pending, null, DateTimeOffset.UtcNow, null, null, [], [], []);
        var json = JsonSerializer.Serialize(AssistantApiResponse.Success(AssistantMessageAcceptedResponse.From(new(message, []))),
            WireContext.AssistantApiResponseAssistantMessageAcceptedResponse);

        using var document = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("data").GetProperty("message").GetProperty("acceptedPolicy").ValueKind);
    }

    [Fact]
    public void A_message_without_owner_attribution_reads_back_a_null_accepted_revision()
    {
        var view = AssistantMessageViewModelResponse.From(new("m", "s", AssistantMessageRole.User, "c", AssistantMessageStatus.Completed, null, DateTimeOffset.UtcNow, null, null, [], [], []));
        var json = JsonSerializer.Serialize(view, WireContext.AssistantMessageViewModelResponse);

        using var document = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("acceptedPolicyRevision").ValueKind);
        Assert.False(document.RootElement.TryGetProperty("acceptedPolicy", out _));
    }

    // ---- Helpers ----

    /// <summary>A session policy whose private members are all distinguishable from the public shape.</summary>
    private static readonly AssistantPolicy PrivatePolicy = AssistantPolicy.Default with
    {
        AutonomyMode = AssistantAutonomyMode.Manual,
        MaxAutonomyMode = AssistantAutonomyMode.AutoReadOnly,
        MaxContextSensitivity = AssistantContextSensitivity.Internal,
        AllowedContextKinds = ["*", "private.context.kind"],
        DeniedCapabilityIds = ["secret.capability"],
        RetentionLabel = "Private retention label"
    };

    private static void AssertNoPrivatePolicy(string json)
    {
        foreach (var forbidden in new[]
                 {
                     "deniedCapabilityIds", "allowedContextKinds", "maxContextSensitivity", "retentionLabel", "contextVisibility",
                     "requiresApprovalForMutations", "\"enabled\"", "secret.capability", "private.context.kind", "Private retention label"
                 })
            Assert.DoesNotContain(forbidden, json, StringComparison.Ordinal);
    }

    private static void AssertPolicy(JsonElement policy, string mode, long revision)
    {
        Assert.Equal(mode, policy.GetProperty("autonomyMode").GetString());
        Assert.Equal("full-auto", policy.GetProperty("maxAutonomyMode").GetString());
        Assert.Equal(["manual", "auto-read-only", "full-auto"], policy.GetProperty("allowedAutonomyModes").EnumerateArray().Select(x => x.GetString()!).ToArray());
        Assert.Equal(revision, policy.GetProperty("revision").GetInt64());
        Assert.Equal(4, policy.EnumerateObject().Count());
    }

    private static void AssertFailure(int status, JsonDocument body, int expectedStatus, string code)
    {
        Assert.Equal(expectedStatus, status);
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("data").ValueKind);
        var error = body.RootElement.GetProperty("error");
        Assert.Equal(code, error.GetProperty("code").GetString());
        Assert.Equal(expectedStatus, error.GetProperty("statusCode").GetInt32());
    }

    private static async Task AssertUnchangedAsync(Fixture fixture, string sessionId)
    {
        var stored = await fixture.FindAsync(sessionId);
        Assert.Equal(AssistantAutonomyMode.AutoReadOnly, stored.Policy.AutonomyMode);
        Assert.Equal(1, stored.PolicyRevision);
    }

    private static ClaimsPrincipal Principal(string? actor, string? tenant)
    {
        var claims = new List<Claim>();
        if (actor is not null) claims.Add(new(ClaimTypes.NameIdentifier, actor));
        if (tenant is not null) claims.Add(new("elsa.identity.tenant_id", tenant));
        return new(new ClaimsIdentity(claims, "test"));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly IReadOnlyCollection<Endpoint> _endpoints;

        public Fixture(Action<IServiceCollection>? configure = null)
        {
            Root = AssistantTestServices.Create(services =>
            {
                services.AddRouting().AddAssistantEndpoints();
                services.Replace(ServiceDescriptor.Singleton<TimeProvider>(Clock));
                services.AddSingleton<IAssistantProvider, DeterministicAssistantProvider>();
                configure?.Invoke(services);
            });
            Scope = Root.CreateScope();
            var app = new TestEndpointRouteBuilder(Scope.ServiceProvider);
            AssistantApi.MapAssistantApi(app);
            _endpoints = app.DataSources.SelectMany(x => x.Endpoints).ToList();
        }

        public ProposalTestClock Clock { get; } = new();
        public ServiceProvider Root { get; }
        public IServiceScope Scope { get; }
        public IAssistantSessionService Sessions => Scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();

        public Task<AssistantSession> CreateAsync(AssistantPolicy? policy = null) => Sessions.CreateAsync(new(
            Tenant, Actor, "conversation-1", DeterministicAssistantProvider.Id, "explain", "Autonomy session", policy ?? AssistantPolicy.Default,
            new Dictionary<string, string>()));

        public async Task<AssistantSession> FindAsync(string sessionId) => (await Sessions.FindAsync(sessionId))!;

        public Task<(int Status, JsonDocument Body)> ChangeAsync(string sessionId, object body) => SendAsync("ChangeAutonomy", body, sessionId);

        public async Task<JsonElement> DetailAsync(string sessionId)
        {
            var (status, body) = await SendRawAsync("GetSession", null, sessionId);
            Assert.Equal(200, status);
            return body.RootElement.GetProperty("data");
        }

        public Task<(int Status, JsonDocument Body)> SendAsync(string operation, object body, string? sessionId = null, ClaimsPrincipal? user = null)
            => SendRawAsync(operation, JsonSerializer.Serialize(body), sessionId, user);

        public async Task<(int Status, JsonDocument Body)> SendRawAsync(string operation, string? json, string? sessionId = null, ClaimsPrincipal? user = null)
        {
            var (status, body) = await SendRawResponseAsync(operation, json, sessionId, user);
            return (status, JsonDocument.Parse(body));
        }

        /// <summary>Runs the session's SSE route to the end of the admitted turn and returns the raw event text.</summary>
        public async Task<string> StreamAsync(string sessionId)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var (_, body) = await SendRawResponseAsync("StreamSession", null, sessionId, aborted: timeout.Token);
            Assert.False(timeout.IsCancellationRequested, "The stream did not finish its turn.");
            return body;
        }

        public async Task<(int Status, string Body)> SendRawResponseAsync(string operation, string? json, string? sessionId = null, ClaimsPrincipal? user = null,
            CancellationToken aborted = default)
        {
            var endpoint = Assert.Single(_endpoints, x => x.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName == "ElsaAIApiEndpoints" + operation);
            using var request = Root.CreateScope();
            var context = new DefaultHttpContext { RequestServices = request.ServiceProvider, User = user ?? Principal(Actor, Tenant), RequestAborted = aborted };
            if (sessionId is not null)
                context.Request.RouteValues["sessionId"] = sessionId;
            if (json is not null)
            {
                var bytes = Encoding.UTF8.GetBytes(json);
                context.Request.ContentType = "application/json";
                context.Request.Body = new MemoryStream(bytes);
                context.Request.ContentLength = bytes.Length;
            }
            var response = new MemoryStream();
            context.Response.Body = response;

            await endpoint.RequestDelegate!(context);

            return (context.Response.StatusCode, Encoding.UTF8.GetString(response.ToArray()));
        }

        public void Dispose()
        {
            Scope.Dispose();
            Root.Dispose();
        }
    }

    /// <summary>An installed context source that commits one policy change while a prompt is being authorized.</summary>
    private sealed class PolicyChangingSource : IAssistantContextProvider
    {
        public AssistantContextProviderDescriptor Descriptor { get; } = new("autonomy.source", "autonomy.module", "*", ["autonomy.context"], ["1"], []);
        public IAssistantSessionPolicyService Policies { get; set; } = null!;
        public AssistantSession? ChangeOnce { get; set; }

        public async ValueTask<AssistantContextContribution> CollectAsync(AssistantContextRequest request, CancellationToken cancellationToken = default)
        {
            if (ChangeOnce is { } session)
            {
                ChangeOnce = null;
                var changed = await Policies.ChangeAutonomyAsync(new(session.Id, session.ActorId, session.TenantId, AssistantAutonomyMode.FullAuto, 1), cancellationToken);
                Assert.Equal(AssistantSessionPolicyOutcome.Succeeded, changed.Outcome);
            }
            return new([], []);
        }
    }

    private sealed class ForwardingProposals(IAssistantProposalService inner) : IAssistantProposalService
    {
        public Task<AssistantActionProposal> AddAsync(AssistantActionProposal proposal, CancellationToken cancellationToken = default) => inner.AddAsync(proposal, cancellationToken);
        public Task<AssistantActionProposal?> FindAsync(string proposalId, CancellationToken cancellationToken = default) => inner.FindAsync(proposalId, cancellationToken);
        public Task<AssistantResult<AssistantActionProposal>> ApproveAsync(string proposalId, string actorId, string? expectedRevision = null, string? comment = null, CancellationToken cancellationToken = default)
            => inner.ApproveAsync(proposalId, actorId, expectedRevision, comment, cancellationToken);
        public Task<AssistantResult<AssistantActionProposal>> DenyAsync(string proposalId, string actorId, string? reason, CancellationToken cancellationToken = default)
            => inner.DenyAsync(proposalId, actorId, reason, cancellationToken);
        public Task<AssistantResult<AssistantProposalExecutionResult>> ExecuteAsync(string proposalId, string actorId, string? expectedRevision = null, CancellationToken cancellationToken = default)
            => inner.ExecuteAsync(proposalId, actorId, expectedRevision, cancellationToken);
        public Task<AssistantResult<AssistantProposalExecutionResult>> AcknowledgeAsync(string sessionId, string invocationId, string actorId, AssistantClientAcknowledgement acknowledgement, CancellationToken cancellationToken = default)
            => inner.AcknowledgeAsync(sessionId, invocationId, actorId, acknowledgement, cancellationToken);
        public Task<AssistantToolResult?> FindResultAsync(string proposalId, CancellationToken cancellationToken = default) => inner.FindResultAsync(proposalId, cancellationToken);
    }
}
