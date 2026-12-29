using Company.Connector.Activities;
using Elsa.Activities;
using Elsa.Integrations.Sdk.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Company.Connector.Tests;

public sealed class PingTests
{
    [Fact]
    public async Task Ping_returns_the_response_body()
    {
        await using var harness = ConnectorHarness.Create(configure: services => services.AddConnector());
        harness.Connections.Add("company", "Bearer", "token");
        harness.Http.ResponseContent = "pong";
        var ping = ActivatorUtilities.CreateInstance<Ping>(harness.Services);
        ping.Connection = new ConnectionReference("company", "http");

        Assert.Equal("pong", await ping.CompleteAsync());
    }
}
