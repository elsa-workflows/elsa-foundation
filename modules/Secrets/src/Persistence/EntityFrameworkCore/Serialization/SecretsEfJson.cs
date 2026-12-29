using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.Serialization;

internal static class SecretsEfJson
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(Elsa.Serialization.Core.JsonBaseline.Options);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
