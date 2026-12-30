using CShells.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Example.Shipping;

[ShellFeature("Shipping.Rates")]
public sealed class ShippingFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services) => services.AddShipping();
}
