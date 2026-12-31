using Elsa.Primitives.Identity;

namespace Elsa.AI.Core;

internal static class AssistantIds
{
    public static string NewId() => ShortIdentityGenerator.Generate(DateTimeOffset.UtcNow);
}
