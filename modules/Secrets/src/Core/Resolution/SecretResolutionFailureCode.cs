using System.Text.Json.Serialization;

namespace Elsa.Secrets.Core.Resolution;

[JsonConverter(typeof(JsonStringEnumConverter<SecretResolutionFailureCode>))]
public enum SecretResolutionFailureCode
{
    None,
    NotFound,
    Inactive,
    Expired,
    Revoked,
    Deleted,
    TypeMismatch,
    ScopeMismatch,
    StoreUnavailable,
    Unauthorized,
    CorruptState
}
