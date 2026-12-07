-- Reconstruct the changed definitions of Essentials 4.0 preview.3078
-- (ef70e5acd7fa8b07cfad4a6c0ca9a229a039f20a) on a fresh fixture.
-- The upgrade validates the complete predecessor catalog fingerprint.

PRAGMA foreign_keys = OFF;

CREATE TEMP TABLE "fixture_FoundationJournalPlayback" AS SELECT rowid AS previous_rowid, "Partition", "Actor", "Position", "Activity", "Ordinal", "Sequence", "Revision", "CommitOrdinal", "Observation", "RecordedAt" FROM "FoundationJournalPlayback";
CREATE TEMP TABLE "fixture_FoundationPreparedRootStarts" AS SELECT rowid AS previous_rowid, "Reference", "Tenant", "Actor", "Partition", "Operation", "Fingerprint", "Deadline", "FirstRevision" FROM "FoundationPreparedRootStarts";
CREATE TEMP TABLE "fixture_FoundationRootBirths" AS SELECT rowid AS previous_rowid, "Reference", "Tenant", "Actor", "Partition", "Creation", "Creator", "FirstRevision", "Fingerprint" FROM "FoundationRootBirths";
CREATE TEMP TABLE "fixture_FoundationSequencedJournal" AS SELECT rowid AS previous_rowid, "Partition", "Position", "Actor", "Revision", "FirstSequence", "LastSequence", "EntryBytes", "RecordedAt" FROM "FoundationSequencedJournal";

DROP TABLE "FoundationJournalPlayback";

DROP TABLE "FoundationPreparedRootStarts";

DROP TABLE "FoundationRootBirths";

DROP TABLE "FoundationSequencedJournal";

CREATE TABLE "FoundationJournalPlayback" ("Partition" integer NOT NULL, "Actor" TEXT COLLATE BINARY NOT NULL, "Position" INTEGER NOT NULL,
"Activity" TEXT COLLATE BINARY NOT NULL, "Ordinal" INTEGER NOT NULL CHECK ("Ordinal" >= 0),
"Sequence" INTEGER NOT NULL CHECK ("Sequence" > 0),
"Revision" INTEGER NOT NULL CHECK ("Revision" > 0),
"CommitOrdinal" integer NOT NULL CHECK ("CommitOrdinal" >= 0),
"Observation" text NOT NULL, "RecordedAt" INTEGER NOT NULL,
PRIMARY KEY ("Partition", "Actor", "Activity"),
UNIQUE ("Partition", "Actor", "Ordinal"),
UNIQUE ("Partition", "Actor", "Sequence"),
FOREIGN KEY ("Partition", "Position") REFERENCES "FoundationSequencedJournal" ("Partition", "Position") ON DELETE CASCADE) STRICT;

CREATE TABLE "FoundationPreparedRootStarts" ("Reference" TEXT NOT NULL PRIMARY KEY CHECK (length("Reference") = 64),
"Tenant" TEXT NOT NULL,
"Actor" TEXT NOT NULL,
"Partition" integer NOT NULL REFERENCES "Partitions" ("Id"),
"Operation" TEXT NOT NULL CHECK (length("Operation") = 64),
"Fingerprint" TEXT NOT NULL CHECK (length("Fingerprint") = 67),
"Deadline" INTEGER NOT NULL CHECK ("Deadline" > 0), "FirstRevision" INTEGER CHECK ("FirstRevision" > 0)) STRICT;

CREATE TABLE "FoundationRootBirths" ("Reference" TEXT NOT NULL PRIMARY KEY,
"Tenant" TEXT NOT NULL CHECK (length("Tenant") BETWEEN 1 AND 64 AND instr("Tenant", char(0)) = 0
    AND "Tenant" NOT GLOB '*[^a-z0-9-]*'),
"Actor" TEXT NOT NULL,
"Partition" INTEGER NOT NULL REFERENCES "Partitions" ("Id"),
"Creation" INTEGER NOT NULL,
"Creator" TEXT NOT NULL,
"FirstRevision" INTEGER NOT NULL DEFAULT 1 CHECK ("FirstRevision" > 0), "Fingerprint" TEXT NOT NULL,
UNIQUE ("Actor", "Creation")) STRICT;

CREATE TABLE "FoundationSequencedJournal" ("Partition" integer NOT NULL, "Position" INTEGER NOT NULL,
"Actor" TEXT COLLATE BINARY NOT NULL, "Revision" INTEGER NOT NULL CHECK ("Revision" > 0),
"FirstSequence" INTEGER NOT NULL CHECK ("FirstSequence" > 0),
"LastSequence" INTEGER NOT NULL CHECK ("LastSequence" BETWEEN "FirstSequence" AND 9007199254740991
    AND "LastSequence" - "FirstSequence" < 2147483647),
"EntryBytes" INTEGER NOT NULL CHECK ("EntryBytes" > 0),
"RecordedAt" INTEGER NOT NULL,
PRIMARY KEY ("Partition", "Actor", "LastSequence"),
UNIQUE ("Partition", "Position"),
FOREIGN KEY ("Partition", "Position") REFERENCES "Journal" ("Partition", "Position") ON DELETE CASCADE) STRICT;

CREATE INDEX "IX_FoundationPreparedRootStarts_Deadline" ON "FoundationPreparedRootStarts" ("Tenant", "Deadline", "Reference");

CREATE INDEX "kernel_playback_commit" ON "FoundationJournalPlayback" ("Partition", "Position");

CREATE TRIGGER kernel_keep_root_first_revision BEFORE UPDATE OF "FirstRevision" ON "FoundationRootBirths"
WHEN NEW."FirstRevision" IS DISTINCT FROM OLD."FirstRevision"
BEGIN SELECT RAISE(ABORT, 'A root first revision is immutable'); END;

INSERT INTO "FoundationJournalPlayback" (rowid, "Partition", "Actor", "Position", "Activity", "Ordinal", "Sequence", "Revision", "CommitOrdinal", "Observation", "RecordedAt") SELECT previous_rowid, "Partition", "Actor", "Position", "Activity", "Ordinal", "Sequence", "Revision", "CommitOrdinal", "Observation", "RecordedAt" FROM "fixture_FoundationJournalPlayback";
DROP TABLE "fixture_FoundationJournalPlayback";
INSERT INTO "FoundationPreparedRootStarts" (rowid, "Reference", "Tenant", "Actor", "Partition", "Operation", "Fingerprint", "Deadline", "FirstRevision") SELECT previous_rowid, "Reference", "Tenant", "Actor", "Partition", "Operation", "Fingerprint", "Deadline", "FirstRevision" FROM "fixture_FoundationPreparedRootStarts";
DROP TABLE "fixture_FoundationPreparedRootStarts";
INSERT INTO "FoundationRootBirths" (rowid, "Reference", "Tenant", "Actor", "Partition", "Creation", "Creator", "FirstRevision", "Fingerprint") SELECT previous_rowid, "Reference", "Tenant", "Actor", "Partition", "Creation", "Creator", "FirstRevision", "Fingerprint" FROM "fixture_FoundationRootBirths";
DROP TABLE "fixture_FoundationRootBirths";
INSERT INTO "FoundationSequencedJournal" (rowid, "Partition", "Position", "Actor", "Revision", "FirstSequence", "LastSequence", "EntryBytes", "RecordedAt") SELECT previous_rowid, "Partition", "Position", "Actor", "Revision", "FirstSequence", "LastSequence", "EntryBytes", "RecordedAt" FROM "fixture_FoundationSequencedJournal";
DROP TABLE "fixture_FoundationSequencedJournal";

CREATE TRIGGER kernel_project_root_actor_list AFTER UPDATE ON "Instances"
WHEN NEW."FoundationReference" IS NOT NULL
BEGIN
    DELETE FROM "FoundationActorList"
    WHERE NEW."Retired" AND "Tenant" = NEW."FoundationTenant" AND "Reference" = NEW."FoundationReference";

    INSERT INTO "FoundationActorList" ("Tenant", "Reference", "Status", "EndedAt", "TerminalRevision", "Header", "Type", "Labels")
    SELECT NEW."FoundationTenant", NEW."FoundationReference", NEW."Status", NEW."FoundationTerminalAt",
        NEW."FoundationTerminalRevision", NEW."FoundationHeader",
        NEW."FoundationHeader" -> '$.Model', NEW."FoundationHeader" -> '$.Labels'
    WHERE NOT NEW."Retired" AND (
        OLD."FoundationReference" IS DISTINCT FROM NEW."FoundationReference"
        OR OLD."FoundationHeader" IS DISTINCT FROM NEW."FoundationHeader"
        OR OLD."Status" IS DISTINCT FROM NEW."Status"
        OR OLD."FoundationTerminalAt" IS DISTINCT FROM NEW."FoundationTerminalAt"
        OR OLD."FoundationTerminalRevision" IS DISTINCT FROM NEW."FoundationTerminalRevision")
    ON CONFLICT ("Tenant", "Reference") DO UPDATE SET "Status" = excluded."Status", "EndedAt" = excluded."EndedAt",
        "TerminalRevision" = excluded."TerminalRevision", "Header" = excluded."Header",
        "Type" = excluded."Type", "Labels" = excluded."Labels";

    SELECT RAISE(ABORT, 'Park requires the projected actor header')
    WHERE NOT NEW."Retired" AND (OLD."FoundationParkAt" IS DISTINCT FROM NEW."FoundationParkAt"
        OR OLD."FoundationParkClearingKind" IS DISTINCT FROM NEW."FoundationParkClearingKind")
        AND NOT EXISTS (SELECT 1 FROM "FoundationActorList"
            WHERE "Tenant" = NEW."FoundationTenant" AND "Reference" = NEW."FoundationReference");

    UPDATE "FoundationActorList"
    SET "ParkAt" = NEW."FoundationParkAt", "ParkRevision" = NEW."FoundationParkRevision",
        "ParkFault" = CASE WHEN NEW."FoundationParkAt" IS NOT NULL THEN NEW."Fault" END,
        "ParkResolution" = CASE NEW."FoundationParkClearingKind"
            WHEN 'kernel.terminate' THEN 'terminating' WHEN 'kernel.delete' THEN 'deleting' END
    WHERE NOT NEW."Retired" AND (OLD."FoundationParkAt" IS DISTINCT FROM NEW."FoundationParkAt"
        OR OLD."FoundationParkClearingKind" IS DISTINCT FROM NEW."FoundationParkClearingKind")
        AND "Tenant" = NEW."FoundationTenant" AND "Reference" = NEW."FoundationReference";
END;

CREATE TRIGGER kernel_project_root_playback_scopes AFTER INSERT ON "FoundationSequencedJournal"
BEGIN
    INSERT INTO "FoundationJournalPlayback" ("Partition", "Actor", "Position", "Activity", "Ordinal",
    "Sequence", "Revision", "CommitOrdinal", "Observation", "RecordedAt")
SELECT NEW."Partition", NEW."Actor", NEW."Position", fresh."Activity",
    COALESCE((SELECT "Ordinal" FROM "FoundationJournalPlayback" prior
        WHERE prior."Partition" = NEW."Partition" AND prior."Actor" = NEW."Actor"
        ORDER BY "Ordinal" DESC LIMIT 1), -1) + ROW_NUMBER() OVER (ORDER BY fresh."Slot"),
    NEW."FirstSequence" + fresh."Slot", NEW."Revision", fresh."Slot", fresh."Observation", NEW."RecordedAt"
FROM (
    SELECT observation.*, ROW_NUMBER() OVER (PARTITION BY "Activity" ORDER BY "Slot") AS "First"
    FROM (SELECT "Slot", CAST(json_extract(cell, '$.Frame') AS TEXT) COLLATE BINARY AS "Activity", json_object('NativeStructure', 1, 'Kind', json_extract(cell, '$.Kind'), 'At', json_extract(cell, '$.At'),
    'Frame', json_extract(cell, '$.Frame'), 'Node', json_extract(cell, '$.Node'), 'Parent', json_extract(cell, '$.Parent')) AS "Observation",
    CASE WHEN json_type(cell, '$.NativeStructure') IS NULL THEN 0
        WHEN json_type(cell, '$.NativeStructure') = 'integer' AND CAST(json_extract(cell, '$.NativeStructure') AS TEXT) COLLATE BINARY = '1' AND json_type(cell, '$.Kind') = 'integer'
            AND (typeof(json_extract(cell, '$.At')) = 'integer' AND json_extract(cell, '$.At') BETWEEN -62135596800000 AND 253402300799999) AND NOT EXISTS (
                SELECT 1 FROM json_each(cell) field WHERE field.key IN ('NativeStructure', 'Kind', 'At', 'Frame', 'Node', 'Parent')
                GROUP BY field.key HAVING COUNT(*) > 1)
            AND (
                (CAST(json_extract(cell, '$.Kind') AS TEXT) COLLATE BINARY IN ('0', '-0') AND COALESCE(json_type(cell, '$.Frame'), 'null') = 'null' AND COALESCE(json_type(cell, '$.Node'), 'null') = 'null' AND COALESCE(json_type(cell, '$.Parent'), 'null') = 'null') OR
                (CAST(json_extract(cell, '$.Kind') AS TEXT) COLLATE BINARY = '1' AND (json_type(cell, '$.Frame') = 'text' AND length(CAST(json_extract(cell, '$.Frame') AS TEXT) COLLATE BINARY) > 0) AND COALESCE(json_type(cell, '$.Node'), 'null') = 'null' AND COALESCE(json_type(cell, '$.Parent'), 'null') = 'null') OR
                (CAST(json_extract(cell, '$.Kind') AS TEXT) COLLATE BINARY IN ('2', '3', '4', '5') AND (json_type(cell, '$.Frame') = 'text' AND length(CAST(json_extract(cell, '$.Frame') AS TEXT) COLLATE BINARY) > 0) AND (json_type(cell, '$.Node') = 'text' AND length(CAST(json_extract(cell, '$.Node') AS TEXT) COLLATE BINARY) > 0) AND COALESCE(json_type(cell, '$.Parent'), 'null') IN ('text', 'null')))
            THEN CASE WHEN CAST(json_extract(cell, '$.Kind') AS TEXT) COLLATE BINARY IN ('2', '3', '4', '5') THEN 1 ELSE 0 END
        ELSE 2 END AS "Disposition"
FROM (SELECT CAST(item.key AS INTEGER) AS "Slot", CASE WHEN item.type = 'object' THEN item.value ELSE json_object() END AS cell
FROM "Journal" j, json_each(CASE WHEN json_type(j."Entries") = 'array' THEN j."Entries"
    ELSE json_array(json(j."Entries")) END) item
WHERE j."Partition" = NEW."Partition" AND j."Position" = NEW."Position"
    AND j."Instance" = NEW."Actor" AND j."Revision" = NEW."Revision") parsed) observation
    WHERE observation."Disposition" = 1
) fresh
WHERE fresh."First" = 1 AND NOT EXISTS (
    SELECT 1 FROM "FoundationJournalPlayback" existing WHERE existing."Partition" = NEW."Partition"
        AND existing."Actor" = NEW."Actor" AND existing."Activity" = fresh."Activity");
    INSERT INTO "FoundationJournalPlaybackInvalid" ("Partition", "Actor", "Position", "Sequence")
SELECT NEW."Partition", NEW."Actor", NEW."Position", NEW."FirstSequence" + MIN(invalid."Slot")
FROM (SELECT "Slot", CAST(json_extract(cell, '$.Frame') AS TEXT) COLLATE BINARY AS "Activity", json_object('NativeStructure', 1, 'Kind', json_extract(cell, '$.Kind'), 'At', json_extract(cell, '$.At'),
    'Frame', json_extract(cell, '$.Frame'), 'Node', json_extract(cell, '$.Node'), 'Parent', json_extract(cell, '$.Parent')) AS "Observation",
    CASE WHEN json_type(cell, '$.NativeStructure') IS NULL THEN 0
        WHEN json_type(cell, '$.NativeStructure') = 'integer' AND CAST(json_extract(cell, '$.NativeStructure') AS TEXT) COLLATE BINARY = '1' AND json_type(cell, '$.Kind') = 'integer'
            AND (typeof(json_extract(cell, '$.At')) = 'integer' AND json_extract(cell, '$.At') BETWEEN -62135596800000 AND 253402300799999) AND NOT EXISTS (
                SELECT 1 FROM json_each(cell) field WHERE field.key IN ('NativeStructure', 'Kind', 'At', 'Frame', 'Node', 'Parent')
                GROUP BY field.key HAVING COUNT(*) > 1)
            AND (
                (CAST(json_extract(cell, '$.Kind') AS TEXT) COLLATE BINARY IN ('0', '-0') AND COALESCE(json_type(cell, '$.Frame'), 'null') = 'null' AND COALESCE(json_type(cell, '$.Node'), 'null') = 'null' AND COALESCE(json_type(cell, '$.Parent'), 'null') = 'null') OR
                (CAST(json_extract(cell, '$.Kind') AS TEXT) COLLATE BINARY = '1' AND (json_type(cell, '$.Frame') = 'text' AND length(CAST(json_extract(cell, '$.Frame') AS TEXT) COLLATE BINARY) > 0) AND COALESCE(json_type(cell, '$.Node'), 'null') = 'null' AND COALESCE(json_type(cell, '$.Parent'), 'null') = 'null') OR
                (CAST(json_extract(cell, '$.Kind') AS TEXT) COLLATE BINARY IN ('2', '3', '4', '5') AND (json_type(cell, '$.Frame') = 'text' AND length(CAST(json_extract(cell, '$.Frame') AS TEXT) COLLATE BINARY) > 0) AND (json_type(cell, '$.Node') = 'text' AND length(CAST(json_extract(cell, '$.Node') AS TEXT) COLLATE BINARY) > 0) AND COALESCE(json_type(cell, '$.Parent'), 'null') IN ('text', 'null')))
            THEN CASE WHEN CAST(json_extract(cell, '$.Kind') AS TEXT) COLLATE BINARY IN ('2', '3', '4', '5') THEN 1 ELSE 0 END
        ELSE 2 END AS "Disposition"
FROM (SELECT CAST(item.key AS INTEGER) AS "Slot", CASE WHEN item.type = 'object' THEN item.value ELSE json_object() END AS cell
FROM "Journal" j, json_each(CASE WHEN json_type(j."Entries") = 'array' THEN j."Entries"
    ELSE json_array(json(j."Entries")) END) item
WHERE j."Partition" = NEW."Partition" AND j."Position" = NEW."Position"
    AND j."Instance" = NEW."Actor" AND j."Revision" = NEW."Revision") parsed) invalid WHERE invalid."Disposition" = 2
HAVING COUNT(*) > 0;
INSERT INTO "FoundationJournalPlaybackScopes" ("Partition", "Actor", "Scope", "Activity", "Ordinal", "Sequence", "Known")
WITH RECURSIVE ancestry ("Activity", "Sequence", "Scope", "AncestorSequence", "Parent", "Depth") AS (
    SELECT p."Activity", p."Sequence", p."Activity", p."Sequence", json_extract(p."Observation", '$.Parent') COLLATE BINARY, 0
    FROM "FoundationJournalPlayback" p
    WHERE p."Partition" = NEW."Partition" AND p."Actor" = NEW."Actor" AND p."Position" = NEW."Position"
    UNION ALL
    SELECT a."Activity", a."Sequence", parent."Activity", parent."Sequence", json_extract(parent."Observation", '$.Parent') COLLATE BINARY, a."Depth" + 1
    FROM ancestry a JOIN "FoundationJournalPlayback" parent ON parent."Partition" = NEW."Partition"
        AND parent."Actor" = NEW."Actor" AND parent."Activity" = a."Parent"
        AND parent."Sequence" < a."AncestorSequence"
    WHERE a."Depth" < 255
), verified AS (
    SELECT "Activity", MAX(CASE WHEN "Parent" IS NULL THEN 1 ELSE 0 END) AS "Known"
    FROM ancestry GROUP BY "Activity"
)
SELECT NEW."Partition", NEW."Actor", a."Scope", a."Activity",
    COALESCE((SELECT "Ordinal" FROM "FoundationJournalPlaybackScopes" prior
        WHERE prior."Partition" = NEW."Partition" AND prior."Actor" = NEW."Actor" AND prior."Scope" = a."Scope"
            AND prior."Sequence" < NEW."FirstSequence"
        ORDER BY prior."Sequence" DESC LIMIT 1), -1) +
            ROW_NUMBER() OVER (PARTITION BY a."Scope" ORDER BY a."Sequence") AS "Ordinal",
    a."Sequence", v."Known"
FROM ancestry a JOIN verified v ON v."Activity" = a."Activity"
WHERE v."Known" = 1 OR a."Depth" = 0;
END;

CREATE TRIGGER kernel_project_root_sequenced_journal AFTER INSERT ON "Journal"
WHEN NEW."Revision" > 0 AND EXISTS (SELECT 1 FROM "FoundationRootBirths" b
    WHERE b."Actor" = NEW."Instance" AND b."Partition" = NEW."Partition" AND b."Creation" = 1)
BEGIN
    INSERT INTO "FoundationSequencedJournal" (
    "Partition", "Position", "Actor", "Revision", "FirstSequence", "LastSequence", "EntryBytes", "RecordedAt")
SELECT NEW."Partition", NEW."Position", NEW."Instance", NEW."Revision",
    coalesce(prior."LastSequence", 0) + 1,
    coalesce(prior."LastSequence", 0) + (CASE WHEN json_type(NEW."Entries") = 'array'
    THEN max(json_array_length(NEW."Entries"), 1) ELSE 1 END),
    octet_length(NEW."Entries"), CAST((julianday('now') - 2440587.5) * 86400000 AS INTEGER)
FROM (SELECT 1) sentinel LEFT JOIN (SELECT "LastSequence", "Revision" FROM "FoundationSequencedJournal"
    WHERE "Partition" = NEW."Partition" AND "Actor" = NEW."Instance"
    ORDER BY "LastSequence" DESC LIMIT 1) prior ON true
WHERE prior."Revision" IS NULL OR prior."Revision" < NEW."Revision";
    SELECT RAISE(ABORT, 'Sequenced journal requires increasing revisions') WHERE changes() <> 1;
END;

CREATE TRIGGER kernel_project_root_workflow_history AFTER UPDATE OF "FoundationReference", "Revision" ON "Instances"
WHEN NEW."FoundationReference" IS NOT NULL AND NOT NEW."Retired" AND
    (OLD."FoundationReference" IS DISTINCT FROM NEW."FoundationReference" OR OLD."Revision" IS DISTINCT FROM NEW."Revision")
BEGIN
    INSERT INTO "FoundationWorkflowHistory" ("Tenant", "Reference", "Revision", "UpdatedAt")
    SELECT b."Tenant", b."Reference", NEW."Revision", CASE WHEN NEW."FoundationTerminalRevision" = NEW."Revision"
        THEN NEW."FoundationTerminalAt" ELSE CAST((julianday('now') - 2440587.5) * 86400000 AS INTEGER) END
    FROM "FoundationRootBirths" b
    WHERE b."Tenant" = NEW."FoundationTenant" AND b."Reference" = NEW."FoundationReference"
        AND b."Actor" = NEW."Id" AND b."Partition" = NEW."Partition" AND b."Creation" = 1
        AND (OLD."FoundationReference" IS NULL AND NEW."Revision" = b."FirstRevision" OR
            OLD."FoundationReference" = NEW."FoundationReference" AND NEW."Revision" = OLD."Revision" + 1
            AND NEW."FoundationWriteRevision" = NEW."Revision")
    ON CONFLICT ("Tenant", "Reference") DO UPDATE SET "Revision" = excluded."Revision", "UpdatedAt" = excluded."UpdatedAt"
    WHERE "FoundationWorkflowHistory"."Revision" < excluded."Revision";
    SELECT RAISE(ABORT, 'Workflow history requires the next qualified root checkpoint') WHERE changes() <> 1;
END;

CREATE TRIGGER kernel_require_root_actor_list BEFORE UPDATE ON "Instances"
WHEN NEW."FoundationReference" IS NOT NULL AND NOT EXISTS (SELECT 1 FROM main.sqlite_schema
    WHERE type = 'trigger' AND name = 'kernel_project_root_actor_list' AND tbl_name = 'Instances')
BEGIN SELECT RAISE(ABORT, 'Required actor projection is absent'); END;

UPDATE "KernelStoreVersions" SET "JournalCodec" = 0 WHERE "Id" = 2;

PRAGMA foreign_keys = ON;
