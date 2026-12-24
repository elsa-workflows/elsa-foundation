namespace Elsa.Activities.Design.Core.Models;

/// <summary>The catalog providers of activities that a module implements in code, as opposed to authored activities.</summary>
public static class CodeActivityProviders
{
    /// <summary>An activity installed through a registration.</summary>
    public const string Registry = "elsa.activity-registry";

    /// <summary>An activity read from its class by the assembly scan.</summary>
    public const string Clr = "elsa.clr-activity";

    /// <summary>Whether <paramref name="providerKey"/> names a provider of activities implemented in code.</summary>
    public static bool Contains(string providerKey) => providerKey is Registry or Clr;
}
