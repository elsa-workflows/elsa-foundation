using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class StimulusResumeRecipientTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Now = new(2026, 10, 26, 0, 0, 0, TimeSpan.Zero);
    private static readonly WorkflowExecutableIdentity Pin = new("artifact", "definition", "version", "1.0.0", "hash");

    [Fact]
    public void Captured_bookmark_payload_identity_is_canonical_and_keeps_absence_distinct()
    {
        static string Capture(string? json)
        {
            using var document = json is null ? null : JsonDocument.Parse(json);
            var bookmark = Bookmark() with { Payload = document?.RootElement.Clone() };
            return StimulusResumeRecipient.From(new BookmarkStateObservation(bookmark, 7),
                Workflow() with { WorkflowExecutionId = "waiter" }, new("tenant")).RegistrationCapture!.PayloadFingerprint;
        }
        // Independently hashed frame: ASCII "json:" followed by canonical JSON bytes.
        var actual = Capture("""{"items":[1,2],"n":1,"text":"a"}""");
        Assert.True(actual == "12bf78477b021d3fc19b617d117b23b42d3dd4f6fa9bec01727b6cd33e7b97bc",
            $"Bookmark JSON hash golden: Actual={actual}. From Elsa 4's first stable release, this hash is frozen and changes require an explicit decision.");
        Assert.Equal(actual, Capture("""{ "text":"\u0061", "n":1e0, "items":[1.0,2e0] }"""));
        Assert.NotEqual(actual, Capture("""{"items":[2,1],"n":1,"text":"a"}"""));
        Assert.NotEqual(actual, Capture("""{"items":[1,2],"n":2,"text":"a"}"""));
        Assert.NotEqual(Capture("{}"), Capture("{\"n\":null}"));
        Assert.NotEqual(Capture(null), Capture("null"));
    }

    [Fact]
    public void Exact_wait_identity_rejects_recreated_registration_but_does_not_copy_payload()
    {
        var bookmark = Bookmark();
        var recipient = StimulusResumeRecipient.From(bookmark);
        Assert.True(recipient.Matches(bookmark));
        Assert.False(recipient.Matches(bookmark with { CreatedAt = Now.AddTicks(1) }));
        Assert.False(recipient.Matches(bookmark with { ActivityExecutionId = "other" }));
        Assert.False(recipient.Matches(bookmark with { ResumeTargetId = "other" }));
        Assert.False(recipient.Matches(bookmark with { ExpiresAt = Now.AddMinutes(1) }));
        var wire = JsonSerializer.SerializeToNode(recipient, Web)!.AsObject();
        Assert.False(wire.ContainsKey("payload"));
        Assert.True(wire.Remove("expiresAt"));
        Assert.Throws<JsonException>(() => wire.Deserialize<StimulusResumeRecipient>(Web));
    }

    [Fact]
    public void Test_run_scope_remains_distinct_after_round_trip_and_cannot_match_another_scope()
    {
        var test = new WorkflowTestScope("test", Now.AddHours(1), "tenant", new("partition"));
        var source = Workflow() with { RunKind = WorkflowRunKind.TestRun, TestScope = test };
        var saved = StimulusDeliveryScope.From(source, new("tenant"));
        var restored = JsonSerializer.Deserialize<StimulusDeliveryScope>(JsonSerializer.Serialize(saved, Web), Web)!;
        Assert.Equal(test, restored.TestScope);
        Assert.True(restored.Matches(source, new("tenant")));
        Assert.False(restored.Matches(source with { TestScope = new("other", test.ExpiresAt, test.TenantId, test.Partition) }, new("tenant")));
        Assert.False(restored.Matches(source, new("other-provider-scope")));
    }

    [Fact]
    public void Scope_round_trips_absent_facts_and_matches_only_its_own_publisher()
    {
        var unscoped = Workflow() with { Partition = null, RunKind = WorkflowRunKind.Unknown, TenantId = null };
        var saved = StimulusDeliveryScope.From(unscoped, new PersistenceScope("tenant"));
        var restored = JsonSerializer.Deserialize<StimulusDeliveryScope>(JsonSerializer.Serialize(saved, Web), Web)!;
        Assert.Null(restored.Partition);
        Assert.Equal(WorkflowRunKind.Unknown, restored.RunKind);
        Assert.True(restored.Matches(unscoped, new PersistenceScope("tenant")));
        var scope = StimulusDeliveryScope.From(Workflow(), new PersistenceScope("tenant"));
        Assert.True(scope.Matches(Workflow(), new PersistenceScope("tenant")));
        Assert.False(scope.Matches(Workflow() with { RunKind = WorkflowRunKind.TestRun }, new PersistenceScope("tenant")));
        Assert.False(scope.Matches(Workflow() with { TenantId = "other" }, new PersistenceScope("tenant")));
        Assert.False(scope.Matches(Workflow() with { Partition = new("other") }, new PersistenceScope("tenant")));
    }

    [Fact]
    public void Exact_resume_capture_round_trips_immutable_generation_pin_scope_source_and_registration_facts()
    {
        var metadata = new Dictionary<string, string> { ["activation"] = "selected", ["slot"] = "pinned" };
        var original = Bookmark() with { Metadata = metadata };
        var captured = StimulusResumeRecipient.From(new BookmarkStateObservation(original, 7),
            Workflow() with { WorkflowExecutionId = "waiter", PinnedSource = Provenance() }, new("tenant"));
        metadata["activation"] = "changed";
        var wire = JsonSerializer.SerializeToNode(captured, Web)!;
        Assert.DoesNotContain("not copied", wire.ToJsonString());
        var restored = wire.Deserialize<StimulusResumeRecipient>(Web)!;
        Assert.Equal(7, restored.RegistrationCapture!.Generation);
        Assert.Equal(Pin, restored.RegistrationCapture.Executable); Assert.Equal(Provenance(), restored.RegistrationCapture.PinnedSource);
        Assert.Equal("selected", restored.RegistrationCapture.Metadata["activation"]);
        Assert.True(restored.Matches(original with { Metadata = new Dictionary<string, string> { ["activation"] = "selected", ["slot"] = "pinned" } }));
        Assert.False(restored.Matches(original));
        Assert.False(JsonSerializer.SerializeToNode(StimulusResumeRecipient.From(original), Web)!.AsObject().ContainsKey("registrationCapture"));
    }

    [Theory]
    [InlineData("version")] [InlineData("generation")] [InlineData("executable")] [InlineData("scope")]
    [InlineData("pinnedSource")] [InlineData("metadata")] [InlineData("payloadFingerprint")]
    public void Exact_resume_capture_requires_every_field_including_explicit_null_source(string field)
    {
        var wire = JsonSerializer.SerializeToNode(CapturedWait(), Web)!;
        wire["registrationCapture"]!.AsObject().Remove(field);
        Assert.ThrowsAny<JsonException>(() => wire.Deserialize<StimulusResumeRecipient>(Web));
    }

    [Theory]
    [InlineData("version", "0")] [InlineData("version", "2")] [InlineData("generation", "0")]
    [InlineData("metadata", "null")] [InlineData("metadata", "{\"activation\":null}")]
    [InlineData("payloadFingerprint", "\"short\"")] [InlineData("executable", "null")]
    public void Exact_resume_capture_refuses_malformed_facts(string field, string replacement)
    {
        var wire = JsonSerializer.SerializeToNode(CapturedWait(), Web)!;
        wire["registrationCapture"]![field] = JsonNode.Parse(replacement);
        Assert.ThrowsAny<JsonException>(() => wire.Deserialize<StimulusResumeRecipient>(Web));
    }

    [Fact]
    public void Exact_resume_capture_refuses_present_null_duplicate_capture_and_duplicate_metadata_keys()
    {
        var wire = JsonSerializer.SerializeToNode(CapturedWait(), Web)!;
        var json = wire.ToJsonString();
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<StimulusResumeRecipient>(json.Replace("\"generation\":7", "\"generation\":7,\"generation\":8"), Web));
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<StimulusResumeRecipient>(json.Replace("\"metadata\":{}", "\"metadata\":{\"x\":\"a\",\"x\":\"b\"}"), Web));
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<StimulusResumeRecipient>(json.Insert(json.LastIndexOf('}'), ",\"registrationCapture\":null"), Web));
        wire["registrationCapture"] = null;
        Assert.ThrowsAny<JsonException>(() => wire.Deserialize<StimulusResumeRecipient>(Web));
    }

    private static WorkflowExecutableSourceProvenance Provenance() => new("source-reference", "definition", "published-definition",
        "2", "published-definition", "published-version", "published-label", "activation", "slot");
    private static StimulusResumeRecipient CapturedWait() =>
        StimulusResumeRecipient.From(new BookmarkStateObservation(Bookmark(), 7),
            Workflow() with { WorkflowExecutionId = "waiter" }, new("tenant"));
    private static WorkflowExecutionState Workflow() => new("publisher", Pin, WorkflowExecutionStatus.Running, null,
        Now, Now, null, null, null, null, "tenant", new Dictionary<string, string>())
        { Partition = new("partition"), RunKind = WorkflowRunKind.PublishedRun };
    private static BookmarkState Bookmark() => new("wait", "waiter", "activity", "node", "resume", "event", "named",
        JsonSerializer.SerializeToElement(new { secret = "not copied" }), new Dictionary<string, string>(), Now, null);
}
