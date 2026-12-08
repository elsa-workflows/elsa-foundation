namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal sealed record SqliteWorkflowHistoryRow(string Reference, InstanceStatus Status, string Header, long UpdatedAt);

    private static IEnumerable<SqliteDefinition> SqliteRootWorkflowHistoryDefinitions(KernelDb db)
    {
        var firstRevision = db.UsesRootInlinePromotion ? """b."FirstRevision" """ : "1 ";
        yield return Table("FoundationWorkflowHistory", """
            "Tenant" TEXT NOT NULL,
            "Reference" TEXT NOT NULL,
            "Revision" INTEGER NOT NULL CHECK ("Revision" > 0),
            "UpdatedAt" INTEGER NOT NULL CHECK ("UpdatedAt" > 0),
            PRIMARY KEY ("Tenant", "Reference"),
            FOREIGN KEY ("Tenant", "Reference") REFERENCES "FoundationActorList" ("Tenant", "Reference") ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED
            """);
        yield return Index("IX_FoundationWorkflowHistory_Chronology", "FoundationWorkflowHistory", """("Tenant", "UpdatedAt" DESC, "Reference")""");
        if (WritesRootList(db)) yield break;
        yield return new("trigger", "kernel_project_root_workflow_history", "Instances", $"""
            CREATE TRIGGER kernel_project_root_workflow_history AFTER UPDATE OF "FoundationReference", "Revision" ON "Instances"
            WHEN NEW."FoundationReference" IS NOT NULL AND NOT NEW."Retired" AND
                (OLD."FoundationReference" IS DISTINCT FROM NEW."FoundationReference" OR OLD."Revision" IS DISTINCT FROM NEW."Revision")
            BEGIN
                INSERT INTO "FoundationWorkflowHistory" ("Tenant", "Reference", "Revision", "UpdatedAt")
                SELECT b."Tenant", b."Reference", NEW."Revision", CASE WHEN NEW."FoundationTerminalRevision" = NEW."Revision"
                    THEN NEW."FoundationTerminalAt" ELSE {SqliteCommitDialect.MillisecondClock} END
                FROM "FoundationRootBirths" b
                WHERE b."Tenant" = NEW."FoundationTenant" AND b."Reference" = NEW."FoundationReference"
                    AND b."Actor" = NEW."Id" AND b."Partition" = NEW."Partition" AND b."Creation" = 1
                    AND (OLD."FoundationReference" IS NULL AND NEW."Revision" = {firstRevision}OR
                        OLD."FoundationReference" = NEW."FoundationReference" AND NEW."Revision" = OLD."Revision" + 1
                        AND NEW."FoundationWriteRevision" = NEW."Revision")
                ON CONFLICT ("Tenant", "Reference") DO UPDATE SET "Revision" = excluded."Revision", "UpdatedAt" = excluded."UpdatedAt"
                WHERE "FoundationWorkflowHistory"."Revision" < excluded."Revision";
                SELECT RAISE(ABORT, 'Workflow history requires the next qualified root checkpoint') WHERE changes() <> 1;
            END
            """);
    }
}
