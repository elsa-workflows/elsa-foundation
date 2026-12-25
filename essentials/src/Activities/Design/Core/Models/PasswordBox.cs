namespace Elsa.Activities.Design.Core.Models;

/// <summary>An input that is typed into a password box is meant as a secret, whether or not it is also marked as one.</summary>
internal static class PasswordBox
{
    public static bool IsHintedBy(string? uiHint) => string.Equals(uiHint, "password", StringComparison.OrdinalIgnoreCase);
}
