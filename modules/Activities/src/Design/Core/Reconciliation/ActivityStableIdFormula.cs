using System;
using System.Security.Cryptography;
using System.Text;

namespace Elsa.Activities.Design.Core.Reconciliation;

/// <summary>
/// The one implementation of the activity catalog stable id formula. Workflow files, persisted catalogs and generated
/// activity call facades hold these ids, so the output must stay byte-for-byte identical (ADR 0101 section 1).
/// </summary>
/// <remarks>
/// This file is also compiled into the netstandard2.0 <c>Elsa.Workflows.Design.CodeGeneration</c> source
/// generator, which cannot reference this assembly. Keep it free of APIs that netstandard2.0 lacks.
/// </remarks>
internal static class ActivityStableIdFormula
{
    public const char VersionSeparator = '@';

    private const string DefinitionIdPrefix = "actdef_";

    public static string DefinitionId(string activityTypeKey)
    {
        byte[] hash;
        using (var algorithm = SHA256.Create())
            hash = algorithm.ComputeHash(Encoding.UTF8.GetBytes(activityTypeKey));
        return DefinitionIdPrefix + Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary><c>{activityTypeKey}@{version}</c>. The version must be valid SemVer; its build metadata is left out.</summary>
    public static string VersionId(string activityTypeKey, string version)
    {
        var build = version.IndexOf('+');
        return activityTypeKey + VersionSeparator + (build < 0 ? version : version.Substring(0, build));
    }
}
