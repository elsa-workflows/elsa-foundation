using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Activities.Graph.Runtime;

/// <summary>
/// Advertises that this engine can activate graph-backed nodes (<see cref="WellKnownRuntimeActivityConsumers.GraphActivity"/>).
/// </summary>
/// <remarks>
/// Its own type because <c>TryAddEnumerable</c> de-duplicates by implementation type: two capabilities sharing one
/// generic class silently collapse into whichever composed first.
/// </remarks>
internal sealed class GraphActivityConsumerCapability : IRuntimeActivityConsumerCapability
{
    /// <inheritdoc />
    public string ConsumerKey => WellKnownRuntimeActivityConsumers.GraphActivity;

    /// <inheritdoc />
    public IReadOnlyCollection<string> SupportedSchemaVersions { get; } = [RuntimeActivityDescriptor.InitialSchemaVersion];
}
