using Elsa.Activities;
using Microsoft.Extensions.DependencyInjection;

namespace Example.Shipping;

// This library depends on Elsa's public activity contracts alone.
public static class ShippingServices
{
    public static IServiceCollection AddShipping(this IServiceCollection services) =>
        services.AddScoped<RateTable>().AddActivity<CalculateShippingCost>().AddActivity<SendInvoice>();
}

public sealed class RateTable
{
    public long Price(string country, long weight) => checked((country == "NL" ? 4 : 12) * weight);
}

public sealed record Quote([property: Output(Key = "cost")] long Cost, [property: Output(Key = "currency")] string Currency);

[Activity("Shipping.CalculateShippingCost"), Elsa.Activities.Version("1.2.0"), EffectFree]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe), ActivityOutcome("Standard"), ActivityOutcome("Oversize")]
[ActivityPalette(Description = "Quote a shipment in euros. Weights over 20 kg use the oversize outcome.")]
public sealed class CalculateShippingCost(RateTable rates) : Activity<Quote>
{
    [ActivityInput(Key = "country", Description = "Two-letter destination code."), Required]
    public string Country { get; set; } = "";

    [ActivityInput(Key = "weight", Description = "Whole kilograms."), Required]
    public long Weight { get; set; }

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(Weight is < 1 or > 10000 || Country.Length != 2
            ? Fault("InvalidShipment", "Enter a two-letter country and a weight between 1 and 10000 kg.")
            : Complete(new Quote(rates.Price(Country, Weight), "EUR"), Weight > 20 ? "Oversize" : "Standard"));
}

public sealed record Delivery([property: Output(Key = "invoice")] string Invoice);

[Activity("Shipping.SendInvoice"), Elsa.Activities.Version("1.2.0")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe), ActivityOutcome("Done")]
[ActivityPalette(Description = "Wait for a simulated delivery receipt. Resume with true or false. No invoice is sent.")]
public sealed class SendInvoice : StatefulActivity<Delivery, string, bool>
{
    [ActivityInput(Key = "invoice"), Required]
    public string Invoice { get; set; } = "";

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, bool start) =>
        ValueTask.FromResult(Suspend(Invoice, Wait.On("invoice.receipt", Invoice)));

    protected override ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, string state, bool delivered) =>
        ValueTask.FromResult(delivered ? Complete(new Delivery(state)) : Fault("DeliveryFailed", "Delivery was declined."));
}
