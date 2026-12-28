using Elsa.Actors.Addressing;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Addressing;

public sealed class AddressTests
{
    [Fact]
    public void Stored_addresses_keep_their_partition_and_origin()
    {
        AssertAddress(InstanceRef.In(3, "order/17"), "3/order/17", false, false);
        AssertAddress(InstanceRef.ForEvent(3, "order/17"), "e3/order/17", true, false);
        AssertAddress(InstanceRef.ForChild(3, 5, 11, 42), "g3/child/5.11.42", false, true);

        static void AssertAddress(InstanceRef address, string id, bool fromEvent, bool child)
        {
            Assert.Equal(id, address.Id);
            Assert.Equal(id, address.ToString());
            var stored = new InstanceRef(id);
            Assert.Equal(3, stored.Partition);
            Assert.Equal(fromEvent, stored.EventStartAddress);
            Assert.Equal(child, stored.ChildAddress);
            Assert.Equal(fromEvent || child, stored.GeneratedAddress);
        }
    }

    // Existing stores use the hash of the UTF-16 code units, including both halves of a surrogate pair.
    [Theory]
    [InlineData("order-17", 1024, 174)]
    [InlineData("𝄞/订单", 17, 10)]
    [InlineData("A", 1024, 716)]
    [InlineData("a", 1024, 300)]
    public void Existing_names_stay_in_their_partitions(string name, int count, int partition) =>
        Assert.Equal(partition, InstanceRef.Spread(name, count));

    [Fact]
    public void An_exact_creation_is_distinct_from_the_legacy_unqualified_address()
    {
        var address = new CreationAddress("3/order-17", 1);
        Assert.Equal(address, new CreationAddress("3/order-17", 1));
        Assert.NotEqual(address, address with { Creation = 0 });
        Assert.NotEqual(address, address with { Creation = 2 });
    }
}
