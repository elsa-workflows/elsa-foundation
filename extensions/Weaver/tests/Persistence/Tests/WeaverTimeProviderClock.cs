using Elsa.Weaver.Persistence.EntityFrameworkCore.Services;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Weaver.Persistence.Tests;

/// <summary>A process clock, so that a test can drive lease time deterministically.</summary>
internal sealed class WeaverTimeProviderClock(TimeProvider clock) : IWeaverStoreClock
{
    public Task<DateTimeOffset> NowAsync(DbContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(clock.GetUtcNow());
    }
}
