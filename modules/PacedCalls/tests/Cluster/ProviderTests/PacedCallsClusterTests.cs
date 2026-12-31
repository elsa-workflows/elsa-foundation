using System.Diagnostics;
using Elsa.PacedCalls.Core;
using Elsa.Persistence.EntityFrameworkCore.Migrations.ProviderTests;
using Xunit;
using Xunit.Abstractions;

namespace Elsa.PacedCalls.Cluster.ProviderTests;

/// <summary>Three hosts send the orders of many workflows to two endpoints that go down, while hosts are updated and killed.</summary>
public sealed class PacedCallsClusterTests(ITestOutputHelper output)
{
    private const int OrdersPerEndpoint = 45;

    [SkippableTheory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    [InlineData("MySql")]
    public Task Every_workflow_gets_one_result_and_an_endpoint_never_more_than_it_can_take(string provider) =>
        ProviderDatabase.RunAsync(provider, async connectionString =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
            var token = deadline.Token;
            await using var repeatable = await ExternalEndpoint.StartAsync("repeatable", recognizesRepeats: true);
            await using var unrepeatable = await ExternalEndpoint.StartAsync("unrepeatable", recognizesRepeats: false);
            ExternalEndpoint[] endpoints = [repeatable, unrepeatable];
            var started = new List<HostProcess>();
            var step = "start the hosts";
            try
            {
                var one = await StartAsync("one");
                var two = await StartAsync("two");
                var three = await StartAsync("three");

                step = "order during an outage";
                foreach (var endpoint in endpoints) endpoint.IsDown = true;
                var orders = endpoints.SelectMany(endpoint => Enumerable.Range(0, OrdersPerEndpoint).Select(number => new Order(endpoint.Name, number))).ToArray();
                HostProcess[] hosts = [one, two, three];
                await Task.WhenAll(hosts.Select(async (host, index) =>
                {
                    foreach (var order in orders.Where((_, position) => position % hosts.Length == index)) await host.OrderAsync(order, token);
                }));
                await UntilAsync(() => endpoints.All(endpoint => endpoint.Calls.Count > ExternalEndpoint.FailuresBeforeClosing));

                step = "update the app during the outage";
                await Task.WhenAll(hosts.Select(host => host.StopAsync(token)));
                hosts = await Task.WhenAll(StartAsync("one"), StartAsync("two"), StartAsync("three"));
                Assert.All(endpoints, endpoint => Assert.Empty(endpoint.Reports));

                step = "recover, and send at full pace";
                foreach (var endpoint in endpoints) endpoint.IsDown = false;
                await UntilAsync(() => endpoints.All(endpoint => endpoint.Calls.Count(call => call.WasTaken) >= 20));

                step = "use every place";
                foreach (var endpoint in endpoints) endpoint.Hold();
                await UntilAsync(() => endpoints.All(endpoint => endpoint.Held.Length >= ExternalEndpoint.MaxParallelCalls));
                // Long enough for more calls to arrive if something let them through.
                await Task.Delay(ExternalEndpoint.MinInterval * 3, token);
                Assert.All(endpoints, endpoint => Assert.Equal(ExternalEndpoint.MaxParallelCalls, endpoint.Held.Length));

                step = "kill a host in the middle of a call to each endpoint";
                // Every place is taken, so no host is about to send another call and what gets lost is exactly what is held.
                var killed = endpoints.Select(endpoint => endpoint.Held[0].Host).Distinct().ToArray();
                var lost = endpoints.ToDictionary(endpoint => endpoint, endpoint => endpoint.Held.Where(call => killed.Contains(call.Host)).Select(call => call.Order).ToHashSet());
                foreach (var host in hosts.Where(host => killed.Contains(host.Name))) host.Kill();
                foreach (var endpoint in endpoints) endpoint.Release();

                step = "finish";
                var survivor = hosts.First(host => !killed.Contains(host.Name));
                while (await survivor.CountCallsAsync(token) > 0) await Task.Delay(200, token);
                await UntilAsync(() => endpoints.All(endpoint => endpoint.Reports.Select(report => report.Number).Distinct().Count() == OrdersPerEndpoint));

                var period = TimeSpan.FromSeconds(5);
                foreach (var endpoint in endpoints)
                {
                    Assert.InRange(MostWithin(period, endpoint), 1,
                        1 + (int)(period / ExternalEndpoint.MinInterval) + ExternalEndpoint.MaxParallelCalls);
                    for (var order = 0; order < OrdersPerEndpoint; order++) AssertOrder(endpoint, order, lost[endpoint].Contains(order));
                }
            }
            catch
            {
                output.WriteLine($"Failed at: {step}");
                foreach (var endpoint in endpoints) output.WriteLine($"{endpoint.Name}: {endpoint.Calls.Count} calls, {endpoint.Reports.Count} reports");
                foreach (var host in started) output.WriteLine(host.Log);
                throw;
            }
            finally
            {
                foreach (var host in started) host.Dispose();
            }

            async Task<HostProcess> StartAsync(string name)
            {
                var host = HostProcess.Start(new(name, provider, connectionString,
                    [.. endpoints.Select(endpoint => new PacedCallsHost.EndpointSettings(endpoint.Name, endpoint.Address, endpoint.RecognizesRepeats))]));
                lock (started) started.Add(host);
                await host.WaitUntilReadyAsync(token);
                return host;
            }

            async Task UntilAsync(Func<bool> condition)
            {
                while (!condition()) await Task.Delay(50, token);
            }
        });

    private static void AssertOrder(ExternalEndpoint endpoint, int order, bool lostItsHost)
    {
        var gotNoAnswer = lostItsHost || ExternalEndpoint.LosesAnswerOf(order);
        var expected = gotNoAnswer && !endpoint.RecognizesRepeats ? PacedCallOutcome.Unknown
            : ExternalEndpoint.Refuses(order) ? PacedCallOutcome.Rejected
            : PacedCallOutcome.Accepted;
        var report = Assert.Single(endpoint.Reports.Where(report => report.Number == order).Distinct());
        Assert.Equal((order, expected.ToString()), (order, report.Outcome));

        var calls = endpoint.Calls.Where(call => call.Order == order).ToArray();
        Assert.Single(calls.Select(call => call.Id).Distinct());
        Assert.Equal((order, gotNoAnswer && endpoint.RecognizesRepeats ? 2 : 1), (order, calls.Count(call => call.WasTaken)));
    }

    /// <summary>A call that was let through earlier can arrive within the period, so the most is the pace plus the calls under way.</summary>
    private static int MostWithin(TimeSpan period, ExternalEndpoint endpoint)
    {
        var times = endpoint.Calls.Select(call => call.At).Order().ToArray();
        return times.Select((start, index) => times.Skip(index).TakeWhile(time => Stopwatch.GetElapsedTime(start, time) < period).Count()).Max();
    }
}
