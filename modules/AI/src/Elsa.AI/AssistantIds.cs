using Elsa.Primitives.Identity;

namespace Elsa.AI;

internal static class AssistantIds
{
    public static string NewId() => ShortIdentityGenerator.Generate(DateTimeOffset.UtcNow);
}
