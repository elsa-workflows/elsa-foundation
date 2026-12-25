using System.Text.Json;
using Elsa.Weaver.Api;
using Elsa.Weaver.Context;
using Elsa.Weaver.Core;
using Elsa.Weaver.Core.Context;
using Elsa.Weaver.Core.Proposals;
using Elsa.Weaver.Core.Tools;
using Elsa.Weaver.Core.Turns;
using Elsa.Weaver.Tools;

namespace Elsa.Weaver.Tests;

public sealed class WeaverJsonIntegrityTests
{
    [Fact]
    public void Public_data_carriers_require_JSON_instead_of_CLR_object_or_dictionary_values()
    {
        Assert.Equal(typeof(JsonElement?), typeof(WeaverContextAttachment).GetProperty(nameof(WeaverContextAttachment.Content))!.PropertyType);
        Assert.Equal(typeof(IReadOnlyCollection<JsonElement>), typeof(WeaverActionProposal).GetProperty(nameof(WeaverActionProposal.Operations))!.PropertyType);
    }

    [Fact]
    public void API_context_detaches_carried_JSON_before_the_request_document_is_disposed()
    {
        const string raw = """{ "OrderID":9007199254740993, "nil":null, "text":"Ren\u00e9 <+>", "amount":1.00 }""";
        WeaverContextAttachment attachment;
        using (var source = JsonDocument.Parse(raw))
            attachment = new WeaverContextAttachmentRequest { Id = "context", Content = source.RootElement }.ToDomain();
        Assert.Equal(raw, attachment.Content!.Value.GetRawText());
        Assert.Equal(raw, attachment.ToResponse().Content!.Value.GetRawText());
        var context = new WeaverJsonContext(Elsa.Serialization.Core.JsonBaseline.CreateCopy());
        var wire = JsonSerializer.SerializeToElement(attachment.ToResponse(), context.WeaverContextAttachmentResponse);
        Assert.Equal(raw, wire.GetProperty("content").GetRawText());
        Assert.Equal("summary fallback", new WeaverContextAttachmentRequest { Summary = "summary fallback" }.ToDomain().Content!.Value.GetString());
    }

    [Fact]
    public void Proposal_operation_objects_detach_documents_and_collections_and_keep_raw_data()
    {
        const string raw = """{ "op":"add", "OrderTotal":1.00, "nil":null, "large":9007199254740993, "text":"\u0061" }""";
        WeaverActionProposal proposal;
        using (var source = JsonDocument.Parse(raw))
        {
            var operations = new[] { source.RootElement };
            proposal = Proposal(operations);
            operations[0] = default;
        }
        Assert.Equal(raw, Assert.Single(proposal.Operations).GetRawText());
        var context = new WeaverJsonContext(Elsa.Serialization.Core.JsonBaseline.CreateCopy());
        var wire = JsonSerializer.SerializeToElement(proposal, context.WeaverActionProposal);
        Assert.Equal(raw, wire.GetProperty("operations")[0].GetRawText());
        using (var replacement = JsonDocument.Parse("{ \"replacement\":1.0 }"))
            proposal = proposal with { Operations = [replacement.RootElement] };
        Assert.Equal("{ \"replacement\":1.0 }", Assert.Single(proposal.Operations).GetRawText());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("1")]
    [InlineData("[1]")]
    public void Proposal_operations_keep_the_existing_object_shape(string invalid)
    {
        using var source = JsonDocument.Parse(invalid);
        Assert.ThrowsAny<JsonException>(() => Proposal([source.RootElement]));
    }

    [Fact]
    public void Proposal_operations_validate_and_snapshot_the_same_enumeration()
    {
        using var source = JsonDocument.Parse("{\"op\":\"add\"}");
        using var invalid = JsonDocument.Parse("null");
        var changing = new ChangingOperations(source.RootElement, invalid.RootElement);

        var proposal = Proposal(changing);

        Assert.Equal(1, changing.Enumerations);
        Assert.Equal(JsonValueKind.Object, Assert.Single(proposal.Operations).ValueKind);
        Assert.ThrowsAny<JsonException>(() => Proposal([default]));
    }

    private sealed class ChangingOperations(JsonElement first, JsonElement later) : IReadOnlyCollection<JsonElement>
    {
        public int Count => 1;
        public int Enumerations { get; private set; }
        public IEnumerator<JsonElement> GetEnumerator()
        {
            Enumerations++;
            yield return Enumerations == 1 ? first : later;
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static WeaverActionProposal Proposal(IReadOnlyCollection<JsonElement> operations) =>
        new("proposal", "session", null, "capability", "kind", "Title", "Summary", WeaverRisk.ReviewRequired, null,
            [], operations, [], null, [], "resource", "id", true, WeaverActionProposalStatus.AwaitingApproval, null, null,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    [Fact]
    public void Api_attachment_input_and_output_keep_the_same_raw_data_contract()
    {
        const string raw = """{ "OrderID":9007199254740993, "nil":null, "text":"Ren\u00e9", "amount":1.00 }""";
        var context = new WeaverJsonContext(Elsa.Serialization.Core.JsonBaseline.CreateCopy());
        var body = "{\"id\":\"raw\",\"content\":" + raw + "}";
        var request = Assert.IsType<WeaverContextAttachmentRequest>(JsonSerializer.Deserialize(body,
            context.GetTypeInfo(typeof(WeaverContextAttachmentRequest))!));
        Assert.Equal(raw, request.Content!.Value.GetRawText());
        var response = request.ToDomain().ToResponse();
        Assert.Equal(raw, response.Content!.Value.GetRawText());
        var wire = JsonSerializer.SerializeToElement(response, Elsa.Serialization.Core.JsonBaseline.Options);
        Assert.Equal(raw, wire.GetProperty("content").GetRawText());
        Assert.Equal(9007199254740993L, wire.GetProperty("content").GetProperty("OrderID").GetInt64());
    }

    [Fact]
    public void Retained_disclosure_rebuilds_enums_and_raw_data_with_the_same_value_digest()
    {
        const string raw = "{ \"UpperKey\": \"\\u0061\", \"number\": 100000000000000000000000000000000000001.0, \"nil\": null }";
        var json = JsonDocument.Parse(raw).RootElement.Clone();
        var target = new WeaverResourceTarget("module", "resource", "id", "1");
        var attachment = new WeaverContextAttachment("context", "source", "id", "Label", "application/json",
            WeaverContextSensitivity.Internal, "selection", "Summary", json, new Dictionary<string, string>())
        {
            ModuleId = "module", Origin = WeaverContextOrigin.AuthoritativeRead, Target = target,
            Client = new("client", "generation")
        };
        var result = new WeaverToolResult("call", "tool", true, "observed", new("payload", "1", json))
        {
            Receipt = new("invocation", target, target with { Revision = "2" }, WeaverEffectScope.ServerPersisted, new("evidence", "1", json)),
            Access = new("module", "1", target) { InvocationId = "invocation", DisclosureSourceId = "source" }
        };
        var snapshot = new WeaverDisclosureSnapshot([attachment], [result]);
        var record = WeaverDisclosureHistory.Record(snapshot);
        var restored = Assert.IsType<WeaverDisclosureSnapshot>(WeaverDisclosureHistory.Rebuild(record));
        Assert.Equal(record.Digest, WeaverInvocationIntegrity.Digest(snapshot));
        Assert.Equal(record.Digest, WeaverInvocationIntegrity.Digest(restored));
        Assert.Equal(attachment.Sensitivity, Assert.Single(restored.Context).Sensitivity);
        Assert.Equal(attachment.Origin, Assert.Single(restored.Context).Origin);
        Assert.Equal(raw, Assert.IsType<JsonElement>(Assert.Single(restored.Context).Content).GetRawText());
        Assert.Equal(raw, Assert.Single(restored.ToolResults).Receipt!.Evidence.Data.GetRawText());
        var changed = record with { Canonical = record.Canonical.Replace("000000001.0", "000000002.0", StringComparison.Ordinal) };
        Assert.Null(WeaverDisclosureHistory.Rebuild(changed));
    }

    [Fact]
    public void Retained_typed_numbers_remain_readable_and_hash_equivalent()
    {
        var value = new WeaverTurnStarted("turn", 10);
        var retained = WeaverInvocationIntegrity.Canonical(value);
        Assert.Contains("\"maxSteps\":10", retained, StringComparison.Ordinal);
        Assert.Equal(value, JsonSerializer.Deserialize<WeaverTurnStarted>(retained, WeaverInvocationIntegrity.SnapshotOptions));
        Assert.Equal(WeaverInvocationIntegrity.Digest(value), WeaverInvocationIntegrity.DigestCanonical(retained));
    }
}
