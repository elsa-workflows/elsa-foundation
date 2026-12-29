using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Tests;

internal sealed record RuntimeTemplateRow(string ScopeKey, string IncarnationId, long Revision, string ContentJson);

/// <summary>Reads the reusable-activity rows a publication leaves behind. Runtime keeps their entities to itself, so these read the tables.</summary>
internal static class RuntimeTemplateRows
{
    public static Task<List<RuntimeTemplateRow>> ReadTemplatesAsync(this RuntimeDbContext runtime) =>
        runtime.Database.SqlQueryRaw<RuntimeTemplateRow>(
            """SELECT "ScopeKey", "IncarnationId", "Revision", "ContentJson" FROM "elsa_runtime_executable_activity_template" """).ToListAsync();

    public static Task<List<string>> ReadTemplateHashClaimScopesAsync(this RuntimeDbContext runtime) =>
        runtime.Database.SqlQueryRaw<string>(
            """SELECT "ScopeKey" AS "Value" FROM "elsa_runtime_executable_activity_template_hash_claim" """).ToListAsync();
}
