namespace Elsa.Workflows.Design.Core.Authoring;

/// <summary>The kebab-case key a C# name gets in authored state.</summary>
internal static class StableKey
{
    public static string From(string name)
    {
        var characters = name.SelectMany((character, index) =>
            char.IsUpper(character) && index > 0 ? new[] { '-', char.ToLowerInvariant(character) } : [char.ToLowerInvariant(character)]);
        return new string(characters.ToArray()).Replace('_', '-');
    }
}
