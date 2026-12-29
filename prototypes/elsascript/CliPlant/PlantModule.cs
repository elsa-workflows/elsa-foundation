using Elsa.Activities;
using ElsaScript.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Manufacturer;

public sealed class PlantModule : IScriptModule
{
    public IEnumerable<PublishedScript> Publications => [SourcingPolicy.Build(2)];

    public void Configure(IServiceCollection services, string storeDirectory)
    {
        services.AddSingleton<Inventory>().AddSingleton(new Supplier(Path.Join(storeDirectory, "supplier.db")));
        services.AddActivity<StockOnHand>().AddActivity<PlaceOrder>();
        services.AddSingleton<ScriptRunReference>((entry, inputs) =>
            entry == "FulfilOrder" ? inputs.GetProperty("order").GetString() : null);
        services.AddSingleton<ScriptStepLabel>((name, values) => name == "stockOnHand" ? values["arg0"]?.GetValue<string>() : null);
    }
}
