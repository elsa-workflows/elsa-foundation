using System.Text.RegularExpressions;
using Elsa.Foundation.Identity.Core.Iam;
using Microsoft.Extensions.Configuration;

namespace Elsa.Foundation.Identity.AspNetCoreIdentity.Seeding;

/// <summary>A role in the settings of a host. The settings own it: at each start the stored role gets exactly these permissions.</summary>
internal sealed partial class ConfiguredRole
{
    private const string IdPrefix = "configured-";

    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public List<string> Permissions { get; set; } = [];

    // Not public, or the settings could contain it.
    internal string Id => IdPrefix + Name.ToLowerInvariant();

    /// <summary>Whether a stored role comes from the settings, now or at an earlier start.</summary>
    public static bool Owns(RoleRecord role) => role.Id.StartsWith(IdPrefix, StringComparison.OrdinalIgnoreCase);

    /// <exception cref="InvalidOperationException">A role is incomplete, or its name is already taken.</exception>
    public static IReadOnlyList<ConfiguredRole> Read(IEnumerable<IConfigurationSection> sections, string administratorRole)
    {
        var roles = sections.Select(Read).ToList();
        foreach (var role in roles)
        {
            if (string.Equals(role.Name, administratorRole, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Role '{role.Name}' in the settings has the name of the administrator role.");
            if (roles.Count(other => other.Id == role.Id) > 1)
                throw new InvalidOperationException($"Role '{role.Name}' is in the settings more than once.");
        }
        return roles;
    }

    private static ConfiguredRole Read(IConfigurationSection section)
    {
        try
        {
            // By default .NET ignores what it cannot bind, and the role would lose permissions without a word.
            var role = section.Get<ConfiguredRole>(options => options.ErrorOnUnknownConfiguration = true) ?? new();
            if (!NamePattern().IsMatch(role.Name))
                throw new InvalidOperationException("Its Name must have 1 to 100 letters, digits, dots, dashes or underscores.");
            if (role.Permissions.Count == 0 || role.Permissions.Any(string.IsNullOrWhiteSpace))
                throw new InvalidOperationException("It has no Permissions, or an empty one.");
            return role;
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidOperationException($"The role in setting '{section.Path}' is not valid. {exception.Message}", exception);
        }
    }

    [GeneratedRegex(@"\A[A-Za-z0-9._-]{1,100}\z")]
    private static partial Regex NamePattern();
}
