using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>An exact page of the currently persisted pin cleanup pass.</summary>
internal interface IRuntimeExecutablePinScanPage
{
    IReadOnlyList<RuntimeExecutablePin> Items { get; }
    bool HasMore { get; }
}

/// <summary>Visits the open pins in a finite, restartable pass under their ordinary persistence scope.</summary>
/// <remarks>A writer allocates a positive ordinal in the transaction that adds each pin.</remarks>
internal interface IRuntimeExecutablePinScanStore
{
    /// <summary>Reads the next page from a pass whose inclusive insertion boundary was fixed when it opened.</summary>
    ValueTask<IRuntimeExecutablePinScanPage?> ReadScanPageAsync(PersistenceScope scope, int limit,
        CancellationToken cancellationToken = default);

    /// <summary>Advances the exact persisted position after the caller has attempted every pin in the page.</summary>
    ValueTask<bool> TryAdvanceScanAsync(PersistenceScope scope, IRuntimeExecutablePinScanPage page,
        CancellationToken cancellationToken = default);
}
