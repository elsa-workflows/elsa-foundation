using CShells.Features;
using Elsa.Activities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Manufacturer;

[ShellFeature("Plant.Inventory")]
public sealed class InventoryFeature : IShellFeature
{
    public long Frames { get; set; } = 40;
    public long Motors { get; set; } = 12;

    public void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton(new Inventory(Frames, Motors)).AddActivity<StockOnHand>();
}

[ShellFeature("Plant.Purchasing")]
public sealed class PurchasingFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton(sp => new Supplier(Path.Join(sp.GetRequiredService<IHostEnvironment>().ContentRootPath, "supplier.db")))
            .AddActivity<PlaceOrder>();
}
