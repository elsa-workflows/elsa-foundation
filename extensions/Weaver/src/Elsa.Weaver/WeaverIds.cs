using Elsa.Primitives.Identity;

namespace Elsa.Weaver;

internal static class WeaverIds
{
    public static string NewId() => ShortIdentityGenerator.Generate(DateTimeOffset.UtcNow);
}
