using Elsa.AI.Persistence.EntityFrameworkCore.Services;
using Microsoft.EntityFrameworkCore;

namespace Elsa.AI.Persistence.Tests;

/// <summary>A process clock, so that a test can drive lease time deterministically.</summary>
internal sealed class AssistantTimeProviderClock(TimeProvider clock) : AssistantStoreClock
{
    public override Task<DateTimeOffset> NowAsync(DbContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(clock.GetUtcNow());
    }
}
