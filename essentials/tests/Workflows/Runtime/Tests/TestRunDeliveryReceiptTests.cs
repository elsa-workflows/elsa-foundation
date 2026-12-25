using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class TestRunDeliveryReceiptTests
{
    [Fact]
    public void Delivery_digest_pins_canonical_data_and_keeps_the_existing_absent_null_contract()
    {
        // Independently hashed canonical ASCII bytes: {"items":[1e0,2e0],"n":1e0,"text":"a"}.
        const string expected = "b2eaa6f53648c748a7f98db8fcf64a116cebbc27bcabeef7435024530261493f";
        var first = Parse("""{"items":[1,2],"n":1,"text":"a"}""");
        var equivalent = Parse("""{ "text":"\u0061", "n":1e0, "items":[1.0,2e0] }""");
        var actual = TestRunDeliveryReceipt.Digest(first);
        Assert.True(expected == actual, $"Delivery JSON hash golden: Actual={actual}. From Elsa 4's first stable release, this hash is frozen and changes require an explicit decision.");
        Assert.Equal(actual, TestRunDeliveryReceipt.Digest(equivalent));
        Assert.NotEqual(actual, TestRunDeliveryReceipt.Digest(Parse("""{"items":[2,1],"n":1,"text":"a"}""")));
        Assert.NotEqual(actual, TestRunDeliveryReceipt.Digest(Parse("""{"items":[1,2],"n":2,"text":"a"}""")));
        Assert.NotEqual(TestRunDeliveryReceipt.Digest(Parse("{}")), TestRunDeliveryReceipt.Digest(Parse("{\"n\":null}")));
        Assert.Equal(TestRunDeliveryReceipt.Digest(null), TestRunDeliveryReceipt.Digest(Parse("null")));
    }

    private static JsonElement Parse(string json) { using var document = JsonDocument.Parse(json); return document.RootElement.Clone(); }

    [Fact]
    public void Delivery_id_is_stored_in_one_spelling()
    {
        var deliveryId = Guid.NewGuid().ToString("D");
        var receipt = new TestRunDeliveryReceipt("test-run", deliveryId.ToUpperInvariant(), "wait-1", TestRunDeliveryReceipt.Digest(null));

        Assert.Equal(deliveryId, receipt.DeliveryId);
    }
}
