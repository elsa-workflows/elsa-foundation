using System.Text.Json.Serialization;

namespace Elsa.Secrets.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SecretStatus
{
    Active,
    Retired,
    Expired,
    Revoked,
    Deleted
}
