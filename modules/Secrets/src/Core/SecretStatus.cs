using System.Text.Json.Serialization;

namespace Elsa.Secrets.Core;

[JsonConverter(typeof(JsonStringEnumConverter<SecretStatus>))]
public enum SecretStatus
{
    Active,
    Retired,
    Expired,
    Revoked,
    Deleted
}
