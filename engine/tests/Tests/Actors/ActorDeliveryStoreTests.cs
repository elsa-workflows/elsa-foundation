using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Actors;

public sealed class ActorDeliveryStoreTests
{
    [Fact]
    public async Task A_start_only_store_can_return_the_winner_of_a_concurrent_start()
    {
        using var stop = new CancellationTokenSource();
        var store = new StartStore(stop.Token);
        var admission = new RootStartAdmission(store, TimeSpan.FromMinutes(5), pressure: null);

        var result = await admission.AdmitAsync(new("blue", "first", new("counter", "0")), stop.Token);

        Assert.Equal(AdmissionOutcome.Duplicate, result!.Outcome);
        Assert.Equal(store.Winner, result.Actor!.Value.Id);
        Assert.Equal(1, store.Transactions);
    }

    private sealed class StartStore(CancellationToken expected) : IDeliveryStore<IRootStartTransaction>, IRootStartTransaction
    {
        internal string Winner { get; } = new('A', 64);
        internal int Transactions { get; private set; }

        public Task<T> RunAsync<T>(Func<IRootStartTransaction, CancellationToken, Task<T>> work, CancellationToken token,
            bool readOnly = false, CancellationToken? caller = null)
        {
            Assert.Equal(expected, token);
            Assert.False(readOnly);
            Transactions++;
            return work(this, token);
        }

        public Task<RootIssuer> ReadIssuerAsync(CancellationToken token) => Task.FromResult(new RootIssuer(new byte[32], 1));

        public Task<string?> TryCreateRootAsync(string tenant, string operationDigest, RootCreation root, TimeSpan keepFor, CancellationToken token)
        {
            Assert.Equal(expected, token);
            Assert.Equal("blue", tenant);
            Assert.Equal(TimeSpan.FromMinutes(5), keepFor);
            return Task.FromResult<string?>(Winner);
        }

        public Task<string?> FindStartedAsync(string tenant, string operationDigest, CancellationToken token) => Task.FromResult<string?>(null);
        public Task<long> ReadClockAsync(CancellationToken token) => Task.FromResult(0L);
    }
}
