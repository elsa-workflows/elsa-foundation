using System.Text.Json.Serialization;

namespace Elsa.Connections.Core.OAuth;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GrantWriteStatus
{
    Written,
    Conflict,
    Missing
}
