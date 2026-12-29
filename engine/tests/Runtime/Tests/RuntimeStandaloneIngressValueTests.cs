using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Services.Triggers;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class RuntimeStandaloneIngressValueTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 6, 0, 0, 0, TimeSpan.Zero);
    private static readonly PersistenceScope Scope = new("tenant");
    private static readonly WorkflowExecutionPartition Partition = new("partition");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Fact]
    public void AcceptedRequest_RoundTrips()
    {
        var item = Pending();
        var wire = JsonSerializer.Serialize(item, Json);
        var restored = JsonSerializer.Deserialize<RuntimePostCommitOutboxItem>(wire, Json)!;
        Assert.Equal(item.OutboxItemId, restored.OutboxItemId);
        Assert.True(item.IsEquivalentTo(restored));
    }

    [Fact]
    public void Only_a_require_all_source_refuses_a_partial_selection()
    {
        IReadOnlyList<RuntimeSubscriptionRefusal> refusals = [new("other", 1, "input", "missing-required-input")];
        var strict = Source();
        Assert.Throws<ArgumentException>(() => RuntimePostCommitOutboxItem.CreateStandaloneIngress(strict, Delivery(strict, refusals)));
        foreach (var policy in new[] { RuntimeIngressAdmissionPolicy.AcceptAvailable, RuntimeIngressAdmissionPolicy.Independent })
        {
            var source = Source(policy: policy);
            Assert.Single(RuntimePostCommitOutboxItem.CreateStandaloneIngress(source, Delivery(source, refusals)).SubscriptionDelivery.Refusals);
        }
    }

    [Fact]
    public void A_request_that_every_subscription_refused_is_accepted_and_already_settled()
    {
        var source = Source(policy: RuntimeIngressAdmissionPolicy.Independent);
        var refused = new RuntimeSubscriptionDelivery(1, source.OutboxItemId, source.Fingerprint, Scope, [],
            [new("other", 1, "publication", "unpublished")], []);
        Assert.True(RuntimePostCommitOutboxItem.CreateStandaloneIngress(source, refused).SubscriptionDelivery.IsSettled);
    }

    [Fact]
    public void SubscriptionIdentities_DoNotCollapseWhenTargetsShareMaterial()
    {
        var source = Source();
        var first = Recipient(source, "one");
        var second = Recipient(source, "two");
        Assert.Equal(first.Material, second.Material);
        Assert.NotEqual(first.StartIdentity.WorkflowExecutionId, second.StartIdentity.WorkflowExecutionId);
        Assert.NotEqual(first.StartIdentity.EnvelopeId, second.StartIdentity.EnvelopeId);
        Assert.Equal(first.StartIdentity.WorkflowExecutionId, Recipient(source, "one").StartIdentity.WorkflowExecutionId);
    }

    [Fact]
    public void Exact_tenant_and_scope_isolate_source_keys_start_identity_and_acceptance_receipts()
    {
        var absent = Source(tenantId: null);
        var named = Source(tenantId: "tenant");
        var literalNull = Source(tenantId: "null");
        var anotherScope = Source(tenantId: null, scope: new("another-partition"));
        var sources = new[] { absent, named, literalNull, anotherScope };
        Assert.Equal(4, sources.Select(source => source.OutboxItemId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(4, sources.Select(source => source.RequestFingerprint).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(4, sources.Select(source => Recipient(source).StartIdentity.WorkflowExecutionId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(absent.OutboxItemId, Source(tenantId: null).OutboxItemId);
        Assert.Equal(absent.RequestFingerprint, Source(tenantId: null).RequestFingerprint);

        var absentItem = RuntimePostCommitOutboxItem.CreateStandaloneIngress(absent, Delivery(absent));
        var namedItem = RuntimePostCommitOutboxItem.CreateStandaloneIngress(named, Delivery(named));
        var absentRecipient = Assert.Single(absentItem.SubscriptionDelivery.Recipients);
        var namedRecipient = Assert.Single(namedItem.SubscriptionDelivery.Recipients);
        var absentSeal = Seal(absentItem, absentRecipient);
        var namedSeal = Seal(namedItem, namedRecipient);
        var namedReceipt = new RuntimeTargetAcceptanceReceipt(namedRecipient.RecipientId, namedSeal.Fingerprint,
            namedRecipient.StartIdentity, namedRecipient.Material, "actor", Now);
        var absentProgress = Assert.Single(absentItem.SubscriptionDelivery.Progress).CommitDispatch(absentSeal);
        Assert.Throws<ArgumentException>(() => absentProgress.AcceptTarget(namedReceipt));
    }

    [Fact]
    public void Submitted_metadata_is_always_structurally_framed_and_bound_to_the_request_fingerprint()
    {
        var payload = JsonSerializer.SerializeToElement(new { value = 42 });
        var empty = JsonSerializer.SerializeToElement(new { });
        var post = JsonSerializer.SerializeToElement(new { method = "POST", path = "/orders" });
        var get = JsonSerializer.SerializeToElement(new { method = "GET", path = "/orders" });
        var schema = new ValueTypeDescriptor("Test.Payload", schemaVersion: 1);
        var actor = new WorkflowExecutionAuthoritySnapshot("source", "actor");
        string Fingerprint(JsonElement body, JsonElement metadata) => RuntimeStandaloneIngressSource.ComputeRequestFingerprint(Scope, "tenant",
            "trigger", "source", "key", schema, RuntimeIngressAdmission.ComputeSubmittedIntent(body, metadata), actor);
        Assert.NotEqual(Fingerprint(payload, post), Fingerprint(payload, get));
        Assert.NotEqual(Fingerprint(payload, empty), Fingerprint(RuntimeIngressAdmission.ComputeSubmittedIntent(payload, empty), empty));
        Assert.Equal(Fingerprint(payload, post), Fingerprint(payload, post));
        Assert.Throws<ArgumentException>(() => RuntimeIngressAdmission.ComputeSubmittedIntent(payload, JsonSerializer.SerializeToElement("not-an-object")));
    }

    [Fact]
    public void CancelAndSeal_HaveOneIrreversibleWinner_AndClaimsPreserveIt()
    {
        var item = Pending();
        var delivery = item.SubscriptionDelivery;
        var recipient = Assert.Single(delivery.Recipients);
        var pending = Assert.Single(delivery.Progress);
        var seal = Seal(item, recipient);
        Assert.Throws<InvalidOperationException>(() => pending.CancelPending().CommitDispatch(seal));
        var committed = pending.CommitDispatch(seal);
        Assert.Same(committed, committed.CancelPending());
        var sealedItem = item.WithSubscriptionDelivery(delivery.WithProgress(committed));
        var claim = RuntimePostCommitOutboxClaimTransitions.Claim(sealedItem, new("owner", Now, TimeSpan.FromMinutes(1), 1));
        var renewed = RuntimePostCommitOutboxClaimTransitions.Renew(claim.Item, claim, Now.AddSeconds(30), TimeSpan.FromMinutes(1))!;
        Assert.Equal(seal.Fingerprint, Assert.Single(renewed.Item.SubscriptionDelivery.Progress).Seal!.Fingerprint);
        Assert.Throws<ArgumentException>(() => RuntimePostCommitOutboxClaimTransitions.Complete(renewed.Item, renewed,
            new(RuntimePostCommitOutboxStatus.Delivered, Now.AddSeconds(31))));
        Assert.Throws<InvalidOperationException>(() => sealedItem.WithSubscriptionDelivery(delivery));
    }

    [Fact]
    public void A_refused_recipient_is_settled_for_good()
    {
        var item = Pending();
        var delivery = item.SubscriptionDelivery;
        var committed = Assert.Single(delivery.Progress).CommitDispatch(Seal(item, Assert.Single(delivery.Recipients)));
        var refused = Refused(committed);
        Assert.Throws<InvalidOperationException>(() => delivery.WithProgress(refused));

        var settled = delivery.WithProgress(committed).WithProgress(refused);

        Assert.True(settled.IsSettled);
        Assert.Throws<InvalidOperationException>(() => settled.WithProgress(committed));
    }

    [Theory]
    [InlineData(RuntimeIngressControlKind.RetryRecipients)]
    [InlineData(RuntimeIngressControlKind.CancelPendingRecipients)]
    public void An_operator_cannot_reopen_a_refused_recipient(RuntimeIngressControlKind kind)
    {
        var item = Pending();
        var delivery = item.SubscriptionDelivery;
        var committed = Assert.Single(delivery.Progress).CommitDispatch(Seal(item, Assert.Single(delivery.Recipients)));
        var refused = Refused(committed);
        item = item.WithSubscriptionDelivery(delivery.WithProgress(committed));
        item = item.WithSubscriptionDelivery(item.SubscriptionDelivery.WithProgress(refused));

        var result = RuntimeIngressControlRules.Apply(item, new(new(Scope, "tenant"), item.OutboxItemId, item.SourceFingerprint,
            delivery.SelectionFingerprint, "trigger", "operator", "request", Hash, kind,
            [new(refused.RecipientId, RuntimeIngressInspection.ProgressFingerprint(refused))]), Now);

        Assert.Equal(RuntimeIngressControlOutcome.AlreadyRefused, Assert.Single(result.Receipt.Recipients).Outcome);
        Assert.Equal(RuntimeRecipientPhase.TargetRefused, Assert.Single(result.Item.SubscriptionDelivery.Progress).Phase);
    }

    [Fact]
    public void SealedAuthority_SurvivesClaimExpiry_WithoutCarryingAClaimToken()
    {
        var item = Pending();
        var recipient = Assert.Single(item.SubscriptionDelivery.Recipients);
        var seal = Seal(item, recipient);
        var original = item.WithSubscriptionDelivery(item.SubscriptionDelivery.WithProgress(new(recipient.RecipientId, RuntimeRecipientPhase.DispatchCommitted, seal)));
        var first = RuntimePostCommitOutboxClaimTransitions.Claim(original, new("first", Now, TimeSpan.FromSeconds(1), 1));
        var next = RuntimePostCommitOutboxClaimTransitions.Claim(first.Item, new("peer", Now.AddSeconds(2), TimeSpan.FromMinutes(1), 1));
        Assert.NotEqual(first.FencingToken, next.FencingToken);
        Assert.Equal(seal.Fingerprint, Assert.Single(next.Item.SubscriptionDelivery.Progress).Seal!.Fingerprint);
        Assert.Throws<RuntimePostCommitOutboxStaleClaimException>(() => RuntimePostCommitOutboxClaimTransitions.Complete(next.Item, first,
            new(RuntimePostCommitOutboxStatus.FailedFinal, Now.AddSeconds(3), "failure")));
    }

    [Theory]
    [InlineData("1e-29", "0")]
    [InlineData("0.1234567890123456789012345678901", "0.1234567890123456789012345678902")]
    [InlineData("1e1000000", "1e1000001")]
    [InlineData("9007199254740992", "9007199254740993")]
    public void Changed_exact_numeric_payloads_have_distinct_request_fingerprints(string left, string right) =>
        Assert.NotEqual(NumericFingerprint(left), NumericFingerprint(right));

    [Theory]
    [InlineData("100.000", "1e2")]
    [InlineData("-0.000e9999999999999999999999999999999", "0")]
    [InlineData("1.234567890123456789012345678901", "1234567890123456789012345678901e-30")]
    [InlineData("1e9999999999999999999999999999999", "10e9999999999999999999999999999998")]
    public void Equivalent_exact_numeric_payloads_have_the_same_request_fingerprint(string left, string right) =>
        Assert.Equal(NumericFingerprint(left), NumericFingerprint(right));

    [Fact]
    public void Retained_control_facts_own_nested_outcomes_and_refuse_replacement()
    {
        var original = new RuntimeIngressRecipientControlResult("subscription", RuntimeIngressControlOutcome.Cancelled);
        var outcomes = new List<RuntimeIngressRecipientControlResult> { original };
        var receipt = new RuntimeIngressControlReceipt("actor", "request", Hash, RuntimeIngressControlKind.CancelPendingRecipients, Now, outcomes);
        var facts = new RuntimeIngressControlFacts([receipt], []);
        var item = Pending();
        var captured = item.WithSubscriptionDelivery(item.SubscriptionDelivery.WithControlFacts(facts));
        var fingerprint = RuntimeIngressInspection.DeliveryFingerprint(captured);
        outcomes[0] = original with { Outcome = RuntimeIngressControlOutcome.DispatchCommitted };
        outcomes.Clear();
        Assert.Equal(original, Assert.Single(Assert.Single(facts.Receipts).Recipients));
        Assert.Equal(fingerprint, RuntimeIngressInspection.DeliveryFingerprint(captured));
        var changed = new RuntimeIngressControlFacts([receipt], []);
        Assert.Throws<InvalidOperationException>(() => changed.EnsurePreserves(facts));
        Assert.Throws<InvalidOperationException>(() => captured.WithSubscriptionDelivery(captured.SubscriptionDelivery.WithControlFacts(changed)));
    }

    private static RuntimeRecipientProgress Refused(RuntimeRecipientProgress committed) =>
        new(committed.RecipientId, RuntimeRecipientPhase.TargetRefused, committed.Seal);

    private static string NumericFingerprint(string token)
    {
        using var document = JsonDocument.Parse(token);
        return RuntimeStandaloneIngressSource.ComputeRequestFingerprint(Scope, "tenant", "trigger", "source", "key",
            new("Test.Numeric", schemaVersion: 1), document.RootElement, new("source", "actor"));
    }

    private static RuntimeStandaloneIngressSource Source(RuntimeIngressAdmissionPolicy policy = RuntimeIngressAdmissionPolicy.RequireAll,
        string? tenantId = "tenant", PersistenceScope? scope = null)
    {
        scope ??= Scope;
        var schema = new ValueTypeDescriptor("Test.Payload", schemaVersion: 1);
        var payload = JsonSerializer.SerializeToElement(new { value = 42 });
        var actor = new WorkflowExecutionAuthoritySnapshot("standalone-trigger", "source-actor");
        var fingerprint = RuntimeStandaloneIngressSource.ComputeRequestFingerprint(scope, tenantId, "trigger", "Test.Source", "request", schema, payload, actor);
        return new(1, Now, scope, tenantId, Partition, "trigger", 1, 1, "Test.Source", "request", fingerprint,
            schema, payload, policy, actor);
    }

    private static RuntimeSubscriptionRecipient Recipient(RuntimeStandaloneIngressSource source, string id = "subscription") =>
        new(id, id, 1, 1, "definition", "slot", 1, "activation",
            new("artifact", "material-producer", "material-version", "1", Hash),
            new("reference", "Published", "publication", "1", "definition", "version", "1", "activation", "slot"),
            Hash, 1, 1, new Dictionary<string, JsonElement> { ["value"] = JsonSerializer.SerializeToElement(42) },
            new("standalone-trigger", "source-actor"), source.TenantId, source.Partition, new(1, source.Scope, source.OutboxItemId, id));

    private static RuntimeSubscriptionDelivery Delivery(RuntimeStandaloneIngressSource source, IReadOnlyList<RuntimeSubscriptionRefusal>? refusals = null)
    {
        var recipient = Recipient(source);
        return new(1, source.OutboxItemId, source.Fingerprint, source.Scope, [recipient], refusals ?? [], [new(recipient.RecipientId, RuntimeRecipientPhase.Pending)]);
    }
    private static RuntimePostCommitOutboxItem Pending() { var source = Source(); return RuntimePostCommitOutboxItem.CreateStandaloneIngress(source, Delivery(source)); }
    private static RuntimeDispatchSeal Seal(RuntimePostCommitOutboxItem item, RuntimeSubscriptionRecipient recipient) =>
        new(item.OutboxItemId, item.SourceFingerprint, item.SubscriptionDelivery.SelectionFingerprint,
            recipient.RecipientId, recipient.Fingerprint, recipient.StartIdentity, Now);
}
