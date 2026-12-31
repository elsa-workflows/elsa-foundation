using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.PacedCalls.Core.Tests;

public sealed class AddPacedEndpointTests
{
    private static readonly PacedEndpoint Valid = new() { Name = "orders" };

    public static TheoryData<string, PacedEndpoint> Invalid => new()
    {
        { nameof(PacedEndpoint.Name), Valid with { Name = "" } },
        { nameof(PacedEndpoint.Name), Valid with { Name = "orders/new" } },
        { nameof(PacedEndpoint.Name), Valid with { Name = ".." } },
        { nameof(PacedEndpoint.Name), Valid with { Name = new('x', PacedEndpoint.MaxNameLength + 1) } },
        { nameof(PacedEndpoint.MaxParallelCalls), Valid with { MaxParallelCalls = 0 } },
        { nameof(PacedEndpoint.MaxAttempts), Valid with { MaxAttempts = 0 } },
        { nameof(PacedEndpoint.FailuresBeforeClosing), Valid with { FailuresBeforeClosing = 0 } },
        { nameof(PacedEndpoint.MinInterval), Valid with { MinInterval = TimeSpan.FromSeconds(-1) } },
        { nameof(PacedEndpoint.CallTimeout), Valid with { CallTimeout = TimeSpan.Zero } },
        { nameof(PacedEndpoint.CallTimeout), Valid with { CallTimeout = TimeSpan.FromDays(2) } },
        { nameof(PacedEndpoint.MaxAge), Valid with { MaxAge = TimeSpan.MaxValue } },
        { nameof(PacedEndpoint.RetryDelay), Valid with { RetryDelay = new(TimeSpan.Zero, 2, TimeSpan.FromMinutes(1)) } },
        { nameof(PacedEndpoint.TestDelay), Valid with { TestDelay = new(TimeSpan.FromSeconds(1), 0.5, TimeSpan.FromMinutes(1)) } }
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void A_setting_that_cannot_work_is_refused_by_name(string setting, PacedEndpoint endpoint)
    {
        var error = Assert.Throws<ArgumentException>(() => new ServiceCollection().AddPacedEndpoint<Handler>(endpoint));

        Assert.StartsWith(setting, error.Message);
    }

    [Fact]
    public void An_endpoint_can_be_added_once()
    {
        var services = new ServiceCollection().AddPacedEndpoint<Handler>(Valid).AddPacedEndpoint<Handler>(Valid with { Name = "invoices" });

        Assert.Throws<ArgumentException>(() => services.AddPacedEndpoint<Handler>(Valid));
    }

    [Fact]
    public void An_endpoint_knows_what_its_handler_can_do()
    {
        var services = new ServiceCollection().AddPacedEndpoint<Handler>(Valid).AddPacedEndpoint<AbleHandler>(Valid with { Name = "invoices" });

        var endpoints = services.Select(service => service.ImplementationInstance).OfType<PacedEndpointRegistration>().Select(added => added.Endpoint);

        Assert.Equal([(false, false), (true, true)], endpoints.Select(endpoint => (endpoint.HasHealthCheck, endpoint.CanRepeat)));
    }

    private sealed class AbleHandler : IPacedCallHandler, IPacedHealthCheck, IPacedCallLookup
    {
        public Task<CallResult> SendAsync(PacedCall call, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> IsUpAsync(PacedEndpoint endpoint, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<CallResult?> FindAsync(PacedCall call, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Handler : IPacedCallHandler
    {
        public Task<CallResult> SendAsync(PacedCall call, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
