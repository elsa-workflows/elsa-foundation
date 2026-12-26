using Elsa.Serialization.Core;
using Xunit;

namespace Elsa.Serialization.Tests.Unit;

public sealed class JsonHashContractTests
{
    [Fact]
    public void A_contract_gives_the_hash_of_the_hash_input()
    {
        var contract = JsonHashInput.ContractOf<Order>();
        var order = new Order("A-1", OrderState.Paid, 12.50m, [new("pen", 2)], Note: null);
        var noted = order with { Note = "caf\u00e9" };

        Assert.Equal(JsonHashInput.Hash(order), contract.Hash(order));
        Assert.Equal(JsonHashInput.Hash(noted), contract.Hash(noted));
        Assert.NotEqual(contract.Hash(order), contract.Hash(noted));
    }

    private enum OrderState { Open, Paid }

    private sealed record Line(string Item, int Count);

    private sealed record Order(string Id, OrderState State, decimal Total, IReadOnlyList<Line> Lines, string? Note);
}
