namespace Elsa.Modularity.Core.Models;

/// <summary>
/// A shell feature owns something that two generations of the shell can't use at once, and requires the host to restart before replacing that shell generation.
/// </summary>
public sealed record ShellRestartRequirement(string FeatureName);
