using Microsoft.Extensions.Configuration;

namespace Elsa.Foundation.Identity.ExternalAuthentication.SessionRoles;

/// <summary>Gives a session an Elsa role when the identity provider sends a claim with this exact value.</summary>
public sealed class ExternalRoleMapping
{
    /// <summary>The key of a connection in the settings of the host.</summary>
    public string Connection { get; set; } = "";
    /// <summary>The claim in the ID token, such as <c>roles</c> or <c>groups</c>.</summary>
    public string ClaimType { get; set; } = "";
    public string Value { get; set; } = "";
    public string RoleId { get; set; } = "";

    internal static List<ExternalRoleMapping> Read(IEnumerable<IConfigurationSection> sections) => sections.Select(section =>
    {
        // By default .NET ignores what it cannot bind, and a misspelled setting would go unnoticed.
        try { return section.Get<ExternalRoleMapping>(options => options.ErrorOnUnknownConfiguration = true) ?? new(); }
        catch (InvalidOperationException exception) { throw new InvalidOperationException($"The role mapping in setting '{section.Path}' is not valid. {exception.Message}", exception); }
    }).ToList();
}
