using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.PacedCalls.Core.Tests;

public sealed class AddPacedEndpointTests
{
    private static readonly PacedEndpoint Valid = new() { Name = "orders" };

    public static TheoryData<string, PacedEndpoint> Invalid => new()
    {
        { nameof(PacedEndpoint.Name), Valid with { Name = " " } },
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

    private sealed class Handler : IPacedCallHandler
    {
        public Task<CallResult> SendAsync(PacedCall call, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
