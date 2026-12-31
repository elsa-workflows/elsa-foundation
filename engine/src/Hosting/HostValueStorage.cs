using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting;

/// <summary>Gives the engine the storage drivers that this host registered.</summary>
internal sealed class HostValueStorage(IRuntimeDurableValueStorageDriverRegistry drivers) : INativeValueStorage
{
    public async ValueTask<JsonNode> EncodeAsync(NativeStoredValue target, JsonNode value, CancellationToken cancellationToken)
    {
        var encoding = await drivers.GetRequired(target.Driver).EncodeAsync(JsonSerializer.SerializeToElement(value), Context(target), cancellationToken);
        return JsonSerializer.SerializeToNode(encoding) ??
            throw new InvalidOperationException($"Storage driver '{target.Driver}' returned nothing to find the stored value by.");
    }

    public async ValueTask<JsonNode?> DecodeAsync(NativeStoredValue source, JsonNode encoding, CancellationToken cancellationToken) =>
        JsonSerializer.SerializeToNode(await drivers.GetRequired(source.Driver)
            .DecodeAsync(JsonSerializer.SerializeToElement(encoding), Context(source), cancellationToken));

    private static RuntimeStoredValueContext Context(NativeStoredValue value) => new(value.Instance, value.Location);
}
