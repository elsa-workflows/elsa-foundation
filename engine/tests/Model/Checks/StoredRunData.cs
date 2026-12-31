using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>What the store still holds of one run that its Delete must remove.</summary>
internal static class StoredRunData
{
    /// <summary>The number of list, history, output and recorded value rows of the run in <paramref name="reference"/>.</summary>
    internal static Task<long> CountAsync(EngineDb db, string tenant, string reference, CancellationToken token) =>
        db.Database.SqlQuery<long>($"""
            SELECT (SELECT count(*) FROM "elsa_engine_actor_list" WHERE "Tenant" = {tenant} AND "Reference" = {reference})
                + (SELECT count(*) FROM "elsa_engine_workflow_output" WHERE "Tenant" = {tenant} AND "Reference" = {reference})
                + (SELECT count(*) FROM "elsa_engine_recorded_value" WHERE "Tenant" = {tenant} AND "Reference" = {reference})
                + (SELECT count(*) FROM "elsa_engine_recorded_value_read" WHERE "Tenant" = {tenant} AND "Reference" = {reference})
                + (SELECT count(*) FROM "elsa_engine_journal" j JOIN "elsa_engine_root" r ON r."Partition" = j."Partition" AND r."Actor" = j."Actor"
                    WHERE r."Tenant" = {tenant} AND r."Reference" = {reference} AND j."Revision" > 0)
                + (SELECT count(*) FROM "elsa_engine_playback_activity" p JOIN "elsa_engine_root" r ON r."Partition" = p."Partition" AND r."Actor" = p."Actor"
                    WHERE r."Tenant" = {tenant} AND r."Reference" = {reference})
                + (SELECT count(*) FROM "elsa_engine_playback_scope" p JOIN "elsa_engine_root" r ON r."Partition" = p."Partition" AND r."Actor" = p."Actor"
                    WHERE r."Tenant" = {tenant} AND r."Reference" = {reference})
                + (SELECT count(*) FROM "elsa_engine_playback_gap" p JOIN "elsa_engine_root" r ON r."Partition" = p."Partition" AND r."Actor" = p."Actor"
                    WHERE r."Tenant" = {tenant} AND r."Reference" = {reference})
                AS "Value"
            """).SingleAsync(token);
}
