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

CREATE TRIGGER kernel_job_generation BEFORE UPDATE ON Instances
WHEN NEW.Retired = 0 AND OLD.NextJobGeneration IS NOT NULL AND
     (NEW.NextJobGeneration IS NULL OR NEW.NextJobGeneration < OLD.NextJobGeneration)
BEGIN SELECT RAISE(ABORT, 'Job generation counter cannot rewind.'); END;

CREATE TRIGGER kernel_physical_retirement BEFORE UPDATE ON Instances
WHEN OLD.Retired = 1 OR NEW.Retired = 1 AND (OLD.Status = 0 OR NEW.Status <> OLD.Status) AND NOT ((OLD."Status" = 0 AND NEW."Status" = 3
    AND OLD."FoundationReference" IS NOT NULL AND NEW."FoundationReference" = OLD."FoundationReference"
    AND NEW."FoundationWriteRevision" = OLD."Revision" + 1 AND NEW."Revision" = NEW."FoundationWriteRevision"
    AND NEW."FoundationTerminalRevision" = NEW."Revision" AND NEW."FoundationTerminalAt" IS NOT NULL) IS TRUE)AND NOT ((OLD."Status" = 2 AND OLD."FoundationParkAt" IS NOT NULL
    AND NEW."Status" = 3
    AND OLD."FoundationReference" IS NOT NULL AND NEW."FoundationReference" = OLD."FoundationReference"
    AND NEW."FoundationWriteRevision" = OLD."Revision" + 1 AND NEW."Revision" = NEW."FoundationWriteRevision"
    AND NEW."FoundationTerminalRevision" = NEW."Revision" AND NEW."FoundationTerminalAt" IS NOT NULL) IS TRUE)
BEGIN SELECT RAISE(ABORT, 'Physical retirement is irreversible and requires an ended run.'); END;

CREATE TRIGGER kernel_settle_terminal_child_notice AFTER UPDATE OF "Children" ON "Instances"
WHEN OLD."FoundationReference" IS NOT NULL AND OLD."FoundationTerminalRevision" = OLD."Revision"
    AND NOT OLD."Retired" AND NEW."Revision" = OLD."Revision" AND NEW."Children" IS NOT OLD."Children"
BEGIN
    DELETE FROM "Messages"
    WHERE "InboxScope" = -4 AND "Target" = OLD."Id" AND "Partition" = OLD."Partition"
        AND EXISTS (SELECT 1 FROM json_each(OLD."Children") removed WHERE NOT EXISTS (SELECT 1 FROM json_each(coalesce(NEW."Children", '[]')) kept WHERE kept.value = removed.value)
            AND "Messages"."Id" IN (SELECT m."Id" FROM "Messages" m JOIN "FoundationRootBirths" b ON b."Actor" = m."Sender"
    AND b."Partition" = m."Partition" AND b."Tenant" = OLD."FoundationTenant" AND b."Creation" = 1
JOIN "Instances" child ON child."Id" = b."Actor" AND child."Partition" = b."Partition"
    AND child."FoundationReference" = b."Reference" AND child."FoundationTenant" = b."Tenant"
WHERE m."Target" = OLD."Id" AND m."Partition" = OLD."Partition" AND m."InboxScope" = -4
    AND m."Kind" = 'child-finished' AND m."Due" = 0 AND m."EventMatch" IS NULL AND NOT m."Done"
    AND m."ReplyTo" IS NULL AND m."KeepUntil" IS NULL AND m."Payload" IS NULL AND m."JobGeneration" = 0
    AND m."Start" GLOB '!kernel-child-notice/1:*' AND m."Id" = OLD."FoundationReference" || '/child/notice/' || ('c' || length(b."Actor") || '_' || b."Actor" || '_' || b."Creation" || '#' || child."FoundationTerminalRevision" || '.end')
    AND b."Actor" = json_extract(removed.value, '$.Id') AND b."Creation" = json_extract(removed.value, '$.Creation')
    AND child."FoundationTerminalRevision" > 0 AND child."FoundationTerminalAt" IS NOT NULL
    AND (child."Parent" = OLD."Id" OR child."Retired")
    AND json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Final') = 'true' AND json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Id') = ('c' || length(b."Actor") || '_' || b."Actor" || '_' || b."Creation" || '#' || child."FoundationTerminalRevision" || '.end')
    AND json_extract((CASE WHEN json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') = 'text' AND json_valid(json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload')) THEN json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') END), '$.Child') = b."Actor" AND json_extract((CASE WHEN json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') = 'text' AND json_valid(json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload')) THEN json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') END), '$.Creation') = b."Creation"
    AND json_type((CASE WHEN json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') = 'text' AND json_valid(json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload')) THEN json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') END), '$.Creation') = 'integer' AND json_type((CASE WHEN json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') = 'text' AND json_valid(json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload')) THEN json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') END), '$.Final') = 'true'
    AND json_extract((CASE WHEN json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') = 'text' AND json_valid(json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload')) THEN json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') END), '$.Status') = child."Status" AND json_type((CASE WHEN json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') = 'text' AND json_valid(json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload')) THEN json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') END), '$.Status') = 'integer'
    AND coalesce(json_type((CASE WHEN json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') = 'text' AND json_valid(json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload')) THEN json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') END), '$.Output'), 'null') IN ('text', 'null')
    AND child."Status" IN (1, 2, 3)));
END;

CREATE TABLE "FoundationRootOutcomeCommit" ("Marker" INTEGER PRIMARY KEY CHECK ("Marker" = 0)) STRICT;

CREATE TABLE "FoundationRootPendingOutcomes" ("Instance" TEXT NOT NULL,
"Partition" INTEGER NOT NULL,
"Revision" INTEGER NOT NULL,
"Position" INTEGER NOT NULL,
"Entries" TEXT NOT NULL,
"CommitMarker" INTEGER NOT NULL DEFAULT 1 CHECK ("CommitMarker" = 1)
    REFERENCES "FoundationRootOutcomeCommit" ("Marker") DEFERRABLE INITIALLY DEFERRED,
PRIMARY KEY ("Instance", "Partition", "Revision", "Position")) STRICT;

CREATE TRIGGER kernel_preserve_parked_live_job_insert BEFORE INSERT ON "Messages"
WHEN (NEW."InboxScope" = -7 AND NOT NEW."Done" AND NEW."FoundationKeptBy" IS NULL AND EXISTS (SELECT 1 FROM "Instances" i
    WHERE i."Id" = NEW."Target" AND i."Partition" = NEW."Partition" AND i."FoundationReference" IS NOT NULL
        AND i."FoundationParkAt" IS NOT NULL AND i."FoundationParkLiveJob" IS NOT NULL AND NOT i."Retired"
        AND NEW."JobGeneration" = i."NextJobGeneration" - 1)) OR EXISTS (SELECT 1 FROM "FoundationProtectedTimedJobs" p
    WHERE p."Id" = NEW."Id" AND p."InboxScope" = NEW."InboxScope"
        )
BEGIN SELECT RAISE(ABORT, 'Qualified actor preserves the live timed job envelope in its Park'); END;

CREATE TRIGGER kernel_preserve_parked_live_job_delete BEFORE DELETE ON "Messages"
WHEN (OLD."InboxScope" = -7 AND NOT OLD."Done" AND OLD."FoundationKeptBy" IS NULL AND EXISTS (SELECT 1 FROM "Instances" i
    WHERE i."Id" = OLD."Target" AND i."Partition" = OLD."Partition" AND i."FoundationReference" IS NOT NULL
        AND i."FoundationParkAt" IS NOT NULL AND i."FoundationParkLiveJob" IS NOT NULL AND NOT i."Retired"
        AND OLD."JobGeneration" = i."NextJobGeneration" - 1))
BEGIN SELECT RAISE(ABORT, 'Qualified actor preserves the live timed job envelope in its Park'); END;

CREATE TRIGGER kernel_preserve_parked_live_job_update BEFORE UPDATE OF "Id", "InboxScope", "Partition", "Target", "Kind", "Seq", "Due", "JobGeneration", "EventMatch", "Done",
"FoundationKeptBy", "Start", "Payload", "Sender", "ReplyTo", "KeepUntil" ON "Messages"
WHEN (OLD."InboxScope" = -7 AND NOT OLD."Done" AND OLD."FoundationKeptBy" IS NULL AND EXISTS (SELECT 1 FROM "Instances" i
    WHERE i."Id" = OLD."Target" AND i."Partition" = OLD."Partition" AND i."FoundationReference" IS NOT NULL
        AND i."FoundationParkAt" IS NOT NULL AND i."FoundationParkLiveJob" IS NOT NULL AND NOT i."Retired"
        AND OLD."JobGeneration" = i."NextJobGeneration" - 1)) OR (NEW."InboxScope" = -7 AND NOT NEW."Done" AND NEW."FoundationKeptBy" IS NULL AND EXISTS (SELECT 1 FROM "Instances" i
    WHERE i."Id" = NEW."Target" AND i."Partition" = NEW."Partition" AND i."FoundationReference" IS NOT NULL
        AND i."FoundationParkAt" IS NOT NULL AND i."FoundationParkLiveJob" IS NOT NULL AND NOT i."Retired"
        AND NEW."JobGeneration" = i."NextJobGeneration" - 1)) OR EXISTS (SELECT 1 FROM "FoundationProtectedTimedJobs" p
    WHERE p."Id" = OLD."Id" AND p."InboxScope" = OLD."InboxScope"
        ) OR EXISTS (SELECT 1 FROM "FoundationProtectedTimedJobs" p
    WHERE p."Id" = NEW."Id" AND p."InboxScope" = NEW."InboxScope"
        )
BEGIN SELECT RAISE(ABORT, 'Qualified actor preserves the live timed job envelope in its Park'); END;

CREATE TRIGGER kernel_require_root_checkpoint_insert BEFORE INSERT ON "Instances"
WHEN EXISTS (SELECT 1 FROM "Instances" i WHERE i."Id" = NEW."Id" AND i."FoundationReference" IS NOT NULL)
BEGIN SELECT RAISE(ABORT, 'Qualified actor checkpoint requires a qualified update'); END;

CREATE TRIGGER kernel_require_root_checkpoint_writer BEFORE UPDATE ON "Instances"
WHEN (OLD."FoundationReference" IS NOT NULL AND NOT ((NEW."FoundationWriteRevision" = OLD."Revision" + 1
        AND NEW."Revision" = NEW."FoundationWriteRevision"
        AND NEW."FoundationReference" = OLD."FoundationReference" AND NEW."FoundationTenant" = OLD."FoundationTenant"
        AND NEW."Id" = OLD."Id" AND NEW."Partition" = OLD."Partition" AND NOT OLD."Retired" AND (NEW."FoundationParkGeneration" = OLD."FoundationParkGeneration" OR (OLD."Status" = 2 AND NEW."Status" = 0
    AND NEW."FoundationParkGeneration" = OLD."FoundationParkGeneration" + 1))
AND NOT EXISTS (SELECT 1 FROM "Journal" j WHERE j."Partition" = NEW."Partition" AND j."Instance" = NEW."Id"
    AND j."Revision" = NEW."Revision" AND "Entries" GLOB '{"Outcome":*'
    AND CASE WHEN j."Entries" GLOB '{"Outcome":"recovered",*' THEN NOT (OLD."Status" = 2 AND NEW."Status" = 0)
        ELSE j."Entries" GLOB '{"Outcome":"refused",*' AND (NEW."Status", NEW."Retired", NEW."Suspended", NEW."State",
            NEW."StateVersion", NEW."FoundationHeader", NEW."Fault", NEW."History", NEW."Jobs", NEW."Children", NEW."Parent",
            NEW."FoundationParkAt", NEW."FoundationParkRevision", NEW."FoundationParkGeneration",
            NEW."FoundationTerminalRevision", NEW."FoundationTerminalAt", NEW."Model", NEW."Definition",
            NEW."NextJobGeneration", NEW."CustomHandles" , NEW."FoundationStateWire" , NEW."FoundationParkClearing", NEW."FoundationParkClearingKind", NEW."FoundationParkCleared" )
        IS DISTINCT FROM (OLD."Status", OLD."Retired", OLD."Suspended", OLD."State",
            OLD."StateVersion", OLD."FoundationHeader", OLD."Fault", OLD."History", OLD."Jobs", OLD."Children", OLD."Parent",
            OLD."FoundationParkAt", OLD."FoundationParkRevision", OLD."FoundationParkGeneration",
            OLD."FoundationTerminalRevision", OLD."FoundationTerminalAt", OLD."Model", OLD."Definition",
            OLD."NextJobGeneration", OLD."CustomHandles" , OLD."FoundationStateWire" , OLD."FoundationParkClearing", OLD."FoundationParkClearingKind", OLD."FoundationParkCleared" ) END)AND (NEW."FoundationParkJobResult" IS NOT DISTINCT FROM OLD."FoundationParkJobResult"
    OR (OLD."Status" = 0 AND NEW."Status" = 2 AND NOT NEW."Retired" AND OLD."FoundationParkJobResult" IS NULL
        AND NEW."FoundationParkAt" IS NOT NULL AND NEW."FoundationParkRevision" = NEW."Revision"
        AND NEW."Jobs" IS NOT NULL AND NEW."Jobs" = OLD."Jobs" AND NEW."NextJobGeneration" = OLD."NextJobGeneration"
        AND EXISTS (SELECT 1 FROM "Messages" m
    WHERE m."Id" = NEW."FoundationParkJobResult" AND m."InboxScope" = -7 AND m."Kind" = 'job-finished'
        AND m."Target" = NEW."Id" AND m."Partition" = NEW."Partition"
        AND m."EventMatch" IS NULL AND m."Done"
        AND m."FoundationKeptBy" = 0 AND m."JobGeneration" = NEW."NextJobGeneration" - 1
        AND m."Due" = 0 AND m."Start" IS NULL AND m."Payload" IS NOT NULL AND m."Sender" = NEW."Id"
        AND m."ReplyTo" IS NULL AND m."KeepUntil" IS NULL))
    OR (OLD."Status" = 2 AND NEW."Status" = 0 AND NEW."FoundationParkJobResult" IS NULL) OR (OLD."Status" = 2 AND NEW."Status" = 3 AND OLD."Parent" IS NOT NULL
    AND NEW."FoundationParkAt" IS NULL AND NEW."FoundationParkJobResult" IS NULL AND NEW."Jobs" IS NULL))
AND (NEW."FoundationParkLiveJob" IS NOT DISTINCT FROM OLD."FoundationParkLiveJob"
    OR (OLD."Status" = 0 AND NEW."Status" = 2 AND NOT NEW."Retired" AND OLD."FoundationParkLiveJob" IS NULL
        AND NEW."FoundationParkAt" IS NOT NULL AND NEW."FoundationParkRevision" = NEW."Revision"
        AND NEW."Jobs" IS NOT NULL AND NEW."Jobs" = OLD."Jobs" AND NEW."NextJobGeneration" = OLD."NextJobGeneration"
        AND NEW."FoundationParkJobResult" IS NULL AND (SELECT (count(*) = 1 AND max(CASE WHEN "Valid" AND "Kind" = 'job-finished' AND "Due" = 0 THEN "Proof" END)
        = NEW."FoundationParkLiveJob")
    OR (count(*) = 2 AND (max(CASE WHEN "Valid" AND "Kind" = 'kernel.job' AND "Due" = 0 THEN "Proof" END)
            || ':' || max(CASE WHEN "Valid" AND "Kind" = 'kernel.job-deadline' AND "Due" > 0 THEN "Proof" END))
        = NEW."FoundationParkLiveJob"
        AND max(CASE WHEN "Kind" = 'kernel.job-deadline' THEN "Seq" END) < max(CASE WHEN "Kind" = 'kernel.job' THEN "Seq" END))
    FROM (
        SELECT m."Kind", m."Seq", m."Due", m."Id" || '/' || CAST(m."Seq" AS text) || '/' || CAST(m."Due" AS text) AS "Proof",
            (m."EventMatch" IS NULL AND m."Start" IS NULL AND m."Payload" IS NOT NULL
AND m."Sender" = m."Target" AND m."ReplyTo" IS NULL AND m."KeepUntil" IS NULL AND EXISTS (SELECT 1 FROM "FoundationProtectedTimedJobs" p
    WHERE p."Id" = m."Id" AND p."InboxScope" = m."InboxScope"
        AND p."Actor" = m."Target" ) ) AS "Valid"
        FROM "Messages" m WHERE m."Partition" = NEW."Partition" AND m."Target" = NEW."Id"
            AND m."JobGeneration" = NEW."NextJobGeneration" - 1 AND m."InboxScope" = -7 AND NOT m."Done" AND m."FoundationKeptBy" IS NULL
        LIMIT 3
    ) live_job))
    OR (OLD."Status" = 2 AND NEW."Status" = 0 AND NEW."FoundationParkLiveJob" IS NULL) OR (OLD."Status" = 2 AND NEW."Status" = 3 AND OLD."Parent" IS NOT NULL
    AND NEW."FoundationParkAt" IS NULL AND NEW."FoundationParkLiveJob" IS NULL AND NEW."Jobs" IS NULL))
        AND (CASE WHEN EXISTS (SELECT 1 FROM "Journal" j WHERE j."Partition" = NEW."Partition" AND j."Instance" = NEW."Id" AND j."Revision" = NEW."Revision" AND j."Entries" GLOB '{"Outcome":*' AND j."Entries" GLOB '{"Outcome":"clearing-stopped",*' ) THEN
    OLD."Status" = 2 AND NEW."Status" = 2 AND NOT NEW."Retired" AND NEW."Suspended" = OLD."Suspended"
    AND OLD."FoundationParkClearing" IS NOT NULL AND NEW."FoundationParkClearing" IS NULL
    AND NEW."FoundationParkCleared" IS NULL AND OLD."FoundationParkClearingKind" = 'kernel.delete' AND NEW."FoundationParkClearingKind" IS NULL 
    AND OLD."FoundationParkAt" IS NOT NULL AND NEW."FoundationParkAt" = OLD."FoundationParkAt"
        AND NEW."FoundationParkRevision" = OLD."FoundationParkRevision" AND NEW."FoundationTerminalRevision" IS NULL
        AND NEW."FoundationTerminalAt" IS NULL
        AND (NEW."State", NEW."StateVersion", NEW."FoundationHeader", NEW."Fault", NEW."History", NEW."Jobs", NEW."Children",
            NEW."Parent", NEW."Model", NEW."Definition", NEW."NextJobGeneration", NEW."CustomHandles")
        IS NOT DISTINCT FROM (OLD."State", OLD."StateVersion", OLD."FoundationHeader", OLD."Fault", OLD."History", OLD."Jobs",
            OLD."Children", OLD."Parent", OLD."Model", OLD."Definition", OLD."NextJobGeneration", OLD."CustomHandles") AND NEW."FoundationStateWire" IS NOT DISTINCT FROM OLD."FoundationStateWire" 
    AND EXISTS (SELECT 1 FROM "Journal" j WHERE j."Partition" = NEW."Partition" AND j."Instance" = NEW."Id" AND j."Revision" = NEW."Revision" AND j."Entries" GLOB '{"Outcome":*' AND j."Entries" GLOB '{"Outcome":"clearing-stopped",*' 
        AND CASE WHEN json_valid(j."Entries") THEN json_type(j."Entries", '$.Operation') = 'text'
    AND json_extract(j."Entries", '$.Operation') = OLD."FoundationParkClearing"
    AND json_extract(j."Entries", '$.Reason') = 'unavailable'
    AND json_type(j."Entries", '$.Cleared') = 'integer'
    AND json_extract(j."Entries", '$.Cleared') = OLD."FoundationParkCleared"
    AND json_remove(j."Entries", '$.Outcome', '$.Operation', '$.Reason', '$.Cleared') = json_object() ELSE false END)
    AND (SELECT count(*) FROM "Journal" j WHERE j."Partition" = NEW."Partition" AND j."Instance" = NEW."Id" AND j."Revision" = NEW."Revision" ) = 1
    AND (SELECT count(DISTINCT r."Revision") AS "Value" FROM "Journal" r
WHERE r."Instance" = NEW."Id"  AND r."Partition" = NEW."Partition"  AND r."Revision" < NEW."Revision" 
    AND r."Entries" GLOB '{"Outcome":*' AND CASE WHEN r."Entries" GLOB '{"Outcome":"refused",*' AND json_valid(r."Entries")
    THEN json_type(r."Entries", '$.Operation') = 'text'
    AND json_extract(r."Entries", '$.Operation') = OLD."FoundationParkClearing" 
    AND json_extract(r."Entries", '$.Reason') = 'unavailable'
    AND json_remove(r."Entries", '$.Outcome', '$.Operation', '$.Reason') = json_object() ELSE false END
    AND r."Revision" > (
        SELECT max(j."Revision") FROM "Journal" j
        WHERE j."Instance" = NEW."Id"  AND j."Partition" = NEW."Partition"  AND j."Revision" < NEW."Revision" 
            AND j."Entries" GLOB '{"Outcome":*' AND j."Entries" GLOB '{"Outcome":"clearing",*'
    )) >= 4
ELSE ((OLD."Status" = 0 AND NOT NEW."Retired") OR (OLD."Status" = 2 AND NEW."Status" = OLD."Status" AND NOT NEW."Retired" AND (NEW."FoundationParkClearing", NEW."FoundationParkCleared") IS NOT DISTINCT FROM (OLD."FoundationParkClearing", OLD."FoundationParkCleared")AND (OLD."FoundationParkClearing" IS NULL OR EXISTS (SELECT 1 FROM "Journal" j WHERE j."Partition" = NEW."Partition"
    AND j."Instance" = NEW."Id" AND j."Revision" = NEW."Revision" AND j."Entries" GLOB '{"Outcome":"refused",*'))
    AND OLD."FoundationParkAt" IS NOT NULL AND OLD."FoundationParkRevision" > 0
    AND NEW."FoundationParkAt" = OLD."FoundationParkAt" AND NEW."FoundationParkRevision" = OLD."FoundationParkRevision"
    AND NEW."State" = OLD."State" AND NEW."StateVersion" = OLD."StateVersion" AND NEW."FoundationHeader" = OLD."FoundationHeader"
    AND NEW."Fault" IS NOT DISTINCT FROM OLD."Fault" AND NEW."Suspended" = OLD."Suspended"
    AND NEW."History" IS NOT DISTINCT FROM OLD."History" AND OLD."FoundationParkAt" IS NOT NULL AND NEW."FoundationParkAt" = OLD."FoundationParkAt"
        AND NEW."FoundationParkRevision" = OLD."FoundationParkRevision" AND NEW."FoundationTerminalRevision" IS NULL
        AND NEW."FoundationTerminalAt" IS NULL
        AND (NEW."State", NEW."StateVersion", NEW."FoundationHeader", NEW."Fault", NEW."History", NEW."Jobs", NEW."Children",
            NEW."Parent", NEW."Model", NEW."Definition", NEW."NextJobGeneration", NEW."CustomHandles")
        IS NOT DISTINCT FROM (OLD."State", OLD."StateVersion", OLD."FoundationHeader", OLD."Fault", OLD."History", OLD."Jobs",
            OLD."Children", OLD."Parent", OLD."Model", OLD."Definition", OLD."NextJobGeneration", OLD."CustomHandles") AND NEW."FoundationStateWire" IS NOT DISTINCT FROM OLD."FoundationStateWire" ) OR (OLD."Status" = 2 AND NEW."Status" = 0 AND NOT NEW."Retired" AND NOT OLD."Suspended" AND NOT NEW."Suspended"
    AND OLD."FoundationParkAt" IS NOT NULL AND OLD."FoundationParkRevision" > 0 AND OLD."FoundationParkClearing" IS NULL
AND ((OLD."Jobs" IS NULL AND OLD."FoundationParkJobResult" IS NULL AND OLD."FoundationParkLiveJob" IS NULL AND NEW."Jobs" IS NULL AND NEW."FoundationParkJobResult" IS NULL AND NEW."FoundationParkLiveJob" IS NULL)
    OR (OLD."Jobs" IS NOT NULL AND OLD."FoundationParkJobResult" IS NOT NULL
        AND OLD."FoundationParkLiveJob" IS NULL AND 
NEW."Jobs" IS NULL AND NEW."FoundationParkJobResult" IS NULL AND NEW."FoundationParkLiveJob" IS NULL AND NOT EXISTS (
    SELECT 1 FROM "Messages" m WHERE m."Id" = OLD."FoundationParkJobResult" AND m."InboxScope" = -7)
AND NOT EXISTS (SELECT 1 FROM "Messages" m
    WHERE m."Partition" = OLD."Partition" AND m."Target" = OLD."Id" AND m."JobGeneration" = OLD."NextJobGeneration" - 1
        AND m."InboxScope" = -7 AND m."Kind" = 'job-finished'))
    OR (OLD."Jobs" IS NOT NULL AND OLD."FoundationParkJobResult" IS NULL
        AND OLD."FoundationParkLiveJob" IS NOT NULL AND NEW."Jobs" = OLD."Jobs" AND NEW."FoundationParkJobResult" IS NULL AND NEW."FoundationParkLiveJob" IS NULL
        AND (SELECT (count(*) = 1 AND max(CASE WHEN "Valid" AND "Kind" = 'job-finished' AND "Due" = 0 THEN "Proof" END)
        = OLD."FoundationParkLiveJob")
    OR (count(*) = 2 AND (max(CASE WHEN "Valid" AND "Kind" = 'kernel.job' AND "Due" = 0 THEN "Proof" END)
            || ':' || max(CASE WHEN "Valid" AND "Kind" = 'kernel.job-deadline' AND "Due" > 0 THEN "Proof" END))
        = OLD."FoundationParkLiveJob"
        AND max(CASE WHEN "Kind" = 'kernel.job-deadline' THEN "Seq" END) < max(CASE WHEN "Kind" = 'kernel.job' THEN "Seq" END))
    FROM (
        SELECT m."Kind", m."Seq", m."Due", m."Id" || '/' || CAST(m."Seq" AS text) || '/' || CAST(m."Due" AS text) AS "Proof",
            (m."EventMatch" IS NULL AND m."Start" IS NULL AND m."Payload" IS NOT NULL
AND m."Sender" = m."Target" AND m."ReplyTo" IS NULL AND m."KeepUntil" IS NULL AND EXISTS (SELECT 1 FROM "FoundationProtectedTimedJobs" p
    WHERE p."Id" = m."Id" AND p."InboxScope" = m."InboxScope"
        AND p."Actor" = m."Target" ) AND m."Seen" = 0) AS "Valid"
        FROM "Messages" m WHERE m."Partition" = OLD."Partition" AND m."Target" = OLD."Id"
            AND m."JobGeneration" = OLD."NextJobGeneration" - 1 AND m."InboxScope" = -7 AND NOT m."Done" AND m."FoundationKeptBy" IS NULL
        LIMIT 3
    ) live_job)))
     AND NEW."NextJobGeneration" IS NOT DISTINCT FROM OLD."NextJobGeneration"
    AND NEW."FoundationParkAt" IS NULL AND NEW."FoundationParkRevision" IS NULL AND NEW."Fault" IS NULL
    AND NEW."FoundationParkGeneration" = OLD."FoundationParkGeneration" + 1
    AND NEW."State" = OLD."State" AND NEW."StateVersion" = OLD."StateVersion" AND NEW."FoundationHeader" = OLD."FoundationHeader"
    AND NEW."History" IS NOT DISTINCT FROM OLD."History"
AND NEW."FoundationStateWire" IS NOT DISTINCT FROM OLD."FoundationStateWire"
AND NEW."FoundationTerminalRevision" IS NULL AND NEW."FoundationTerminalAt" IS NULL
AND NEW."FoundationParkClearing" IS NULL AND NEW."FoundationParkClearingKind" IS NULL AND NEW."FoundationParkCleared" IS NULL
AND (NEW."Children", NEW."Parent", NEW."Model", NEW."Definition", NEW."CustomHandles")
    IS NOT DISTINCT FROM (OLD."Children", OLD."Parent", OLD."Model", OLD."Definition", OLD."CustomHandles")
    AND EXISTS (SELECT 1 FROM "Journal" j WHERE j."Partition" = NEW."Partition" AND j."Instance" = NEW."Id"
        AND j."Revision" = NEW."Revision" AND "Entries" GLOB '{"Outcome":*' AND j."Entries" GLOB '{"Outcome":"recovered",*')) OR (OLD."Status" = 2 AND NEW."Status" = 3 AND NOT NEW."Suspended"  AND NOT NEW."Retired"
    AND OLD."FoundationParkAt" IS NOT NULL AND OLD."FoundationParkRevision" > 0 AND OLD."FoundationTerminalRevision" IS NULL AND (OLD."FoundationParkClearingKind" IS NULL OR OLD."FoundationParkClearingKind" = 'kernel.terminate')
    AND NEW."FoundationParkAt" IS NULL AND NEW."FoundationParkRevision" IS NULL
    AND NEW."FoundationTerminalRevision" = NEW."Revision" AND NEW."FoundationTerminalAt" IS NOT NULL
    AND NEW."Jobs" IS NULL AND NEW."Children" IS NULL AND NEW."CustomHandles" IS NULL AND OLD."Fault" IS NOT NULL
    AND NOT EXISTS (SELECT 1 FROM "Subscriptions" s WHERE s."Instance" = NEW."Id")
    AND (NEW."State", NEW."StateVersion", NEW."FoundationHeader", NEW."Fault", NEW."History", NEW."Jobs", NEW."Children", NEW."Parent",
    NEW."Model", NEW."Definition", NEW."NextJobGeneration", NEW."CustomHandles" , NEW."FoundationStateWire" ) IS NOT DISTINCT FROM (OLD."State", OLD."StateVersion", OLD."FoundationHeader", OLD."Fault", OLD."History", (CASE WHEN OLD."Parent" IS NOT NULL THEN NULL ELSE OLD."Jobs" END), (CASE WHEN OLD."Parent" IS NOT NULL THEN NULL ELSE OLD."Children" END), OLD."Parent",
    OLD."Model", OLD."Definition", OLD."NextJobGeneration", OLD."CustomHandles" , OLD."FoundationStateWire" )
    AND NOT EXISTS (SELECT 1 FROM "Messages" k WHERE k."Target" = NEW."Id" AND k."Partition" = NEW."Partition"
        AND k."FoundationKeptBy" IS NOT NULL)
    AND EXISTS (SELECT 1 FROM "Journal" j WHERE j."Partition" = NEW."Partition" AND j."Instance" = NEW."Id"
        AND j."Revision" = NEW."Revision" AND (j."Entries" GLOB '{"Outcome":"terminated",*' OR j."Entries" GLOB '{"Outcome":"protected","Disposition":"terminated",*' ))) OR /*discard-end*/ (OLD."Status" = 2 AND NEW."Status" = 2 AND NEW."Suspended" = OLD."Suspended" AND OLD."FoundationParkClearing" IS NOT NULL  AND NOT NEW."Retired"
    AND OLD."FoundationParkAt" IS NOT NULL AND OLD."FoundationParkRevision" > 0 AND OLD."FoundationTerminalRevision" IS NULL AND (OLD."FoundationParkClearingKind" IS NULL OR OLD."FoundationParkClearingKind" = 'kernel.delete')
    AND NEW."FoundationParkAt" IS NULL AND NEW."FoundationParkRevision" IS NULL
    AND NEW."FoundationTerminalRevision" = NEW."Revision" AND NEW."FoundationTerminalAt" IS NOT NULL
    AND NEW."Jobs" IS NULL AND NEW."Children" IS NULL AND NEW."CustomHandles" IS NULL AND OLD."Fault" IS NOT NULL
    AND NOT EXISTS (SELECT 1 FROM "Subscriptions" s WHERE s."Instance" = NEW."Id")
    AND (NEW."State", NEW."StateVersion", NEW."FoundationHeader", NEW."Fault", NEW."History", NEW."Jobs", NEW."Children", NEW."Parent",
    NEW."Model", NEW."Definition", NEW."NextJobGeneration", NEW."CustomHandles" , NEW."FoundationStateWire" ) IS NOT DISTINCT FROM (OLD."State", OLD."StateVersion", OLD."FoundationHeader", OLD."Fault", OLD."History", OLD."Jobs", OLD."Children", OLD."Parent",
    OLD."Model", OLD."Definition", OLD."NextJobGeneration", OLD."CustomHandles" , OLD."FoundationStateWire" )
    AND NOT EXISTS (SELECT 1 FROM "Messages" k WHERE k."Target" = NEW."Id" AND k."Partition" = NEW."Partition"
        AND k."FoundationKeptBy" IS NOT NULL)
    AND EXISTS (SELECT 1 FROM "Journal" j WHERE j."Partition" = NEW."Partition" AND j."Instance" = NEW."Id"
        AND j."Revision" = NEW."Revision" AND (j."Entries" GLOB '{"Outcome":"protected","Disposition":"discarded",*' )))
OR /*clearing-open*/ (OLD."Status" = 2 AND NEW."Status" = 2 AND NOT NEW."Retired" AND NEW."Suspended" = OLD."Suspended"
    AND OLD."FoundationParkClearing" IS NULL AND NEW."FoundationParkClearing" IS NOT NULL AND NEW."FoundationParkCleared" > 0
    AND OLD."FoundationParkAt" IS NOT NULL AND NEW."FoundationParkAt" = OLD."FoundationParkAt"
        AND NEW."FoundationParkRevision" = OLD."FoundationParkRevision" AND NEW."FoundationTerminalRevision" IS NULL
        AND NEW."FoundationTerminalAt" IS NULL
        AND (NEW."State", NEW."StateVersion", NEW."FoundationHeader", NEW."Fault", NEW."History", NEW."Jobs", NEW."Children",
            NEW."Parent", NEW."Model", NEW."Definition", NEW."NextJobGeneration", NEW."CustomHandles")
        IS NOT DISTINCT FROM (OLD."State", OLD."StateVersion", OLD."FoundationHeader", OLD."Fault", OLD."History", OLD."Jobs",
            OLD."Children", OLD."Parent", OLD."Model", OLD."Definition", OLD."NextJobGeneration", OLD."CustomHandles") AND NEW."FoundationStateWire" IS NOT DISTINCT FROM OLD."FoundationStateWire" 
    AND EXISTS (SELECT 1 FROM "Journal" j WHERE j."Partition" = NEW."Partition" AND j."Instance" = NEW."Id"
        AND j."Revision" = NEW."Revision" AND j."Entries" GLOB '{"Outcome":"clearing",*'))
OR /*clearing-page*/ (OLD."Status" = 2 AND NEW."Status" = 2 AND NOT NEW."Retired" AND NEW."Suspended" = OLD."Suspended"
    AND OLD."FoundationParkClearing" IS NOT NULL AND NEW."FoundationParkClearing" = OLD."FoundationParkClearing" AND NEW."FoundationParkClearingKind" = OLD."FoundationParkClearingKind" 
    AND NEW."FoundationParkCleared" > OLD."FoundationParkCleared"
    AND OLD."FoundationParkAt" IS NOT NULL AND NEW."FoundationParkAt" = OLD."FoundationParkAt"
        AND NEW."FoundationParkRevision" = OLD."FoundationParkRevision" AND NEW."FoundationTerminalRevision" IS NULL
        AND NEW."FoundationTerminalAt" IS NULL
        AND (NEW."State", NEW."StateVersion", NEW."FoundationHeader", NEW."Fault", NEW."History", NEW."Jobs", NEW."Children",
            NEW."Parent", NEW."Model", NEW."Definition", NEW."NextJobGeneration", NEW."CustomHandles")
        IS NOT DISTINCT FROM (OLD."State", OLD."StateVersion", OLD."FoundationHeader", OLD."Fault", OLD."History", OLD."Jobs",
            OLD."Children", OLD."Parent", OLD."Model", OLD."Definition", OLD."NextJobGeneration", OLD."CustomHandles") AND NEW."FoundationStateWire" IS NOT DISTINCT FROM OLD."FoundationStateWire" 
    AND NOT EXISTS (SELECT 1 FROM "Journal" j WHERE j."Partition" = NEW."Partition" AND j."Instance" = NEW."Id"
        AND j."Revision" = NEW."Revision")) OR
            (true AND NEW."Retired" AND NEW."State" = 'null' AND NEW."FoundationHeader" IS NULL AND NEW."FoundationStateWire" IS NULL /*retire-jobs*/ AND OLD."Jobs" IS NULL
/*retire-children*/ AND OLD."Children" IS NULL
AND NEW."Parent" IS NULL AND (OLD."Parent" IS NULL OR OLD."FoundationTerminalRevision" = OLD."Revision")
/*retire-handles*/ AND OLD."CustomHandles" IS NULL
/*retire-subscriptions*/ AND NOT EXISTS (SELECT 1 FROM "Subscriptions" s WHERE s."Instance" = NEW."Id")
/*retire-pending*/ AND NOT EXISTS (SELECT 1 FROM "Messages" m WHERE m."Target" = NEW."Id" AND m."Partition" = NEW."Partition"
    AND NOT m."Done" AND (m."InboxScope" <> -4 OR m."KeepUntil" IS NULL OR m."EventMatch" IS NOT NULL))
                AND ((OLD."Status" <> 0 AND NEW."Status" = OLD."Status"
                    AND NEW."FoundationTerminalRevision" = OLD."FoundationTerminalRevision"
                    AND NEW."FoundationTerminalAt" = OLD."FoundationTerminalAt")
                OR (OLD."Status" = 2 AND OLD."FoundationParkAt" IS NOT NULL AND OLD."FoundationTerminalRevision" IS NULL AND (OLD."FoundationParkClearingKind" IS NULL OR OLD."FoundationParkClearingKind" = CASE WHEN NEW."Status" = 3 THEN 'kernel.terminate' ELSE 'kernel.delete' END)
    AND NEW."Status" IN (2, 3) AND NEW."FoundationTerminalRevision" = NEW."Revision" AND NEW."FoundationTerminalAt" IS NOT NULL
    AND NEW."FoundationParkAt" IS NULL AND NEW."FoundationParkRevision" IS NULL
    /*retire-kept*/ AND NOT EXISTS (SELECT 1 FROM "Messages" k WHERE k."Target" = NEW."Id" AND k."Partition" = NEW."Partition"
        AND k."FoundationKeptBy" IS NOT NULL))
                OR (true AND OLD."Status" = 0 AND NEW."Status" = 3
                    AND OLD."FoundationTerminalRevision" IS NULL AND OLD."FoundationTerminalAt" IS NULL
                    AND NEW."FoundationTerminalRevision" = NEW."Revision" AND NEW."FoundationTerminalAt" IS NOT NULL)))) END)OR (OLD."FoundationTerminalRevision" = OLD."Revision" AND NOT OLD."Retired" AND OLD."Children" IS NOT NULL
    AND (NEW."Id" , NEW."Partition" , NEW."Model" , NEW."Definition" , NEW."Status" , NEW."State" , NEW."Jobs" , NEW."NextJobGeneration" , NEW."CustomHandles" , NEW."Revision" , NEW."Parent" , NEW."Fault" , NEW."History" , NEW."Suspended" , NEW."StateVersion" , NEW."Retired" , NEW."FoundationReference" , NEW."FoundationTenant" , NEW."FoundationHeader" , NEW."FoundationWriteRevision" , NEW."FoundationTerminalRevision" , NEW."FoundationTerminalAt" , NEW."FoundationStateWire" , NEW."FoundationParkAt" , NEW."FoundationParkRevision" , NEW."FoundationParkClearing" , NEW."FoundationParkClearingKind" , NEW."FoundationParkCleared" , NEW."FoundationParkGeneration" , NEW."FoundationParkJobResult" , NEW."FoundationParkLiveJob" ) IS (OLD."Id" , OLD."Partition" , OLD."Model" , OLD."Definition" , OLD."Status" , OLD."State" , OLD."Jobs" , OLD."NextJobGeneration" , OLD."CustomHandles" , OLD."Revision" , OLD."Parent" , OLD."Fault" , OLD."History" , OLD."Suspended" , OLD."StateVersion" , OLD."Retired" , OLD."FoundationReference" , OLD."FoundationTenant" , OLD."FoundationHeader" , OLD."FoundationWriteRevision" , OLD."FoundationTerminalRevision" , OLD."FoundationTerminalAt" , OLD."FoundationStateWire" , OLD."FoundationParkAt" , OLD."FoundationParkRevision" , OLD."FoundationParkClearing" , OLD."FoundationParkClearingKind" , OLD."FoundationParkCleared" , OLD."FoundationParkGeneration" , OLD."FoundationParkJobResult" , OLD."FoundationParkLiveJob" )
    AND json_type(coalesce(NEW."Children", '[]')) = 'array'
    AND json_array_length(coalesce(NEW."Children", '[]')) < json_array_length(OLD."Children")
    AND (SELECT count(DISTINCT kept.value) FROM json_each(coalesce(NEW."Children", '[]')) kept)
        = json_array_length(coalesce(NEW."Children", '[]'))
    AND NOT EXISTS (SELECT 1 FROM json_each(coalesce(NEW."Children", '[]')) kept
        WHERE NOT EXISTS (SELECT 1 FROM json_each(OLD."Children") prior WHERE prior.value = kept.value))
    AND NOT EXISTS (SELECT 1 FROM json_each(OLD."Children") removed
        WHERE NOT EXISTS (SELECT 1 FROM json_each(coalesce(NEW."Children", '[]')) kept WHERE kept.value = removed.value) AND NOT EXISTS (SELECT m."Id" FROM "Messages" m JOIN "FoundationRootBirths" b ON b."Actor" = m."Sender"
    AND b."Partition" = m."Partition" AND b."Tenant" = OLD."FoundationTenant" AND b."Creation" = 1
JOIN "Instances" child ON child."Id" = b."Actor" AND child."Partition" = b."Partition"
    AND child."FoundationReference" = b."Reference" AND child."FoundationTenant" = b."Tenant"
WHERE m."Target" = OLD."Id" AND m."Partition" = OLD."Partition" AND m."InboxScope" = -4
    AND m."Kind" = 'child-finished' AND m."Due" = 0 AND m."EventMatch" IS NULL AND NOT m."Done"
    AND m."ReplyTo" IS NULL AND m."KeepUntil" IS NULL AND m."Payload" IS NULL AND m."JobGeneration" = 0
    AND m."Start" GLOB '!kernel-child-notice/1:*' AND m."Id" = OLD."FoundationReference" || '/child/notice/' || ('c' || length(b."Actor") || '_' || b."Actor" || '_' || b."Creation" || '#' || child."FoundationTerminalRevision" || '.end')
    AND b."Actor" = json_extract(removed.value, '$.Id') AND b."Creation" = json_extract(removed.value, '$.Creation')
    AND child."FoundationTerminalRevision" > 0 AND child."FoundationTerminalAt" IS NOT NULL
    AND (child."Parent" = OLD."Id" OR child."Retired")
    AND json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Final') = 'true' AND json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Id') = ('c' || length(b."Actor") || '_' || b."Actor" || '_' || b."Creation" || '#' || child."FoundationTerminalRevision" || '.end')
    AND json_extract((CASE WHEN json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') = 'text' AND json_valid(json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload')) THEN json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') END), '$.Child') = b."Actor" AND json_extract((CASE WHEN json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') = 'text' AND json_valid(json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload')) THEN json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') END), '$.Creation') = b."Creation"
    AND json_type((CASE WHEN json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') = 'text' AND json_valid(json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload')) THEN json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') END), '$.Creation') = 'integer' AND json_type((CASE WHEN json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') = 'text' AND json_valid(json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload')) THEN json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') END), '$.Final') = 'true'
    AND json_extract((CASE WHEN json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') = 'text' AND json_valid(json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload')) THEN json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') END), '$.Status') = child."Status" AND json_type((CASE WHEN json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') = 'text' AND json_valid(json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload')) THEN json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') END), '$.Status') = 'integer'
    AND coalesce(json_type((CASE WHEN json_type((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') = 'text' AND json_valid(json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload')) THEN json_extract((CASE WHEN json_valid(substr(m."Start", 24)) THEN substr(m."Start", 24) END), '$.Payload') END), '$.Output'), 'null') IN ('text', 'null')
    AND child."Status" IN (1, 2, 3))))) IS TRUE))
    OR (NEW."Id" <> OLD."Id" AND EXISTS (SELECT 1 FROM "Instances" i WHERE i."Id" = NEW."Id" AND i."FoundationReference" IS NOT NULL))
BEGIN SELECT RAISE(ABORT, 'Qualified actor checkpoint requires a qualified update'); END;

CREATE TRIGGER kernel_require_root_checkpoint_delete BEFORE DELETE ON "Instances"
WHEN OLD."FoundationReference" IS NOT NULL
BEGIN SELECT RAISE(ABORT, 'Qualified actor checkpoint requires a qualified update'); END;

CREATE TRIGGER kernel_require_root_journal_revision BEFORE INSERT ON "Journal"
WHEN (EXISTS (SELECT 1 FROM "Instances" i WHERE i."Id" = NEW."Instance" AND i."FoundationReference" IS NOT NULL
        AND (i."Partition" <> NEW."Partition" OR NEW."Revision" <> i."Revision" + 1 OR i."Status" <> 0 OR i."Retired")
        AND NOT ((i."Status" = 2 AND NOT i."Retired" AND NEW."Partition" = i."Partition" AND NEW."Revision" = i."Revision" + 1
    AND i."FoundationParkAt" IS NOT NULL AND i."FoundationParkRevision" > 0
    AND (NEW."Entries" = '["parked"]' OR NEW."Entries" GLOB '{"Outcome":"recovered",*' OR NEW."Entries" GLOB '{"Outcome":"refused",*' OR NEW."Entries" GLOB '{"Outcome":"terminated",*' OR NEW."Entries" GLOB '{"Outcome":"clearing",*' OR NEW."Entries" GLOB '{"Outcome":"protected","Disposition":"terminated",*'  OR NEW."Entries" GLOB '{"Outcome":"protected","Disposition":"discarded",*'  OR NEW."Entries" GLOB '{"Outcome":"clearing-stopped",*' )) OR (true AND i."Retired" AND i."Partition" = NEW."Partition" AND NEW."Revision" = -1
            AND NEW."Entries" = '["delete"]' AND NOT EXISTS (
                SELECT 1 FROM "Journal" j WHERE j."Instance" = i."Id" AND j."Partition" = i."Partition" AND j."Revision" = -1))))
OR (NEW."Entries" GLOB '{"Outcome":"clearing-stopped",*' AND NOT EXISTS (
    SELECT 1 FROM "Instances" i WHERE i."Id" = NEW."Instance" AND i."Partition" = NEW."Partition"
        AND i."FoundationReference" IS NOT NULL AND i."Revision" + 1 = NEW."Revision"
        AND i."FoundationParkClearing" IS NOT NULL))OR (NEW."Entries" GLOB '{"Outcome":"recovered",*' AND EXISTS (SELECT 1 FROM "Instances" i WHERE i."Id" = NEW."Instance"
    AND i."FoundationReference" IS NOT NULL AND NOT ((i."Status" = 2 AND NOT i."Retired" AND NOT i."Suspended"
        AND i."Partition" = NEW."Partition" AND NEW."Revision" = i."Revision" + 1
        AND i."FoundationParkAt" IS NOT NULL AND i."FoundationParkRevision" > 0 AND i."FoundationParkClearing" IS NULL
AND ((i."Jobs" IS NULL AND i."FoundationParkJobResult" IS NULL AND i."FoundationParkLiveJob" IS NULL )
    OR (i."Jobs" IS NOT NULL AND i."FoundationParkJobResult" IS NOT NULL
        AND i."FoundationParkLiveJob" IS NULL AND EXISTS (SELECT 1 FROM "Messages" m
    WHERE m."Id" = i."FoundationParkJobResult" AND m."InboxScope" = -7 AND m."Kind" = 'job-finished'
        AND m."Target" = i."Id" AND m."Partition" = i."Partition"
        AND m."EventMatch" IS NULL AND m."Done"
        AND m."FoundationKeptBy" = 0 AND m."JobGeneration" = i."NextJobGeneration" - 1
        AND m."Due" = 0 AND m."Start" IS NULL AND m."Payload" IS NOT NULL AND m."Sender" = i."Id"
        AND m."ReplyTo" IS NULL AND m."KeepUntil" IS NULL))
    OR (i."Jobs" IS NOT NULL AND i."FoundationParkJobResult" IS NULL
        AND i."FoundationParkLiveJob" IS NOT NULL 
        AND (SELECT (count(*) = 1 AND max(CASE WHEN "Valid" AND "Kind" = 'job-finished' AND "Due" = 0 THEN "Proof" END)
        = i."FoundationParkLiveJob")
    OR (count(*) = 2 AND (max(CASE WHEN "Valid" AND "Kind" = 'kernel.job' AND "Due" = 0 THEN "Proof" END)
            || ':' || max(CASE WHEN "Valid" AND "Kind" = 'kernel.job-deadline' AND "Due" > 0 THEN "Proof" END))
        = i."FoundationParkLiveJob"
        AND max(CASE WHEN "Kind" = 'kernel.job-deadline' THEN "Seq" END) < max(CASE WHEN "Kind" = 'kernel.job' THEN "Seq" END))
    FROM (
        SELECT m."Kind", m."Seq", m."Due", m."Id" || '/' || CAST(m."Seq" AS text) || '/' || CAST(m."Due" AS text) AS "Proof",
            (m."EventMatch" IS NULL AND m."Start" IS NULL AND m."Payload" IS NOT NULL
AND m."Sender" = m."Target" AND m."ReplyTo" IS NULL AND m."KeepUntil" IS NULL AND EXISTS (SELECT 1 FROM "FoundationProtectedTimedJobs" p
    WHERE p."Id" = m."Id" AND p."InboxScope" = m."InboxScope"
        AND p."Actor" = m."Target" ) ) AS "Valid"
        FROM "Messages" m WHERE m."Partition" = i."Partition" AND m."Target" = i."Id"
            AND m."JobGeneration" = i."NextJobGeneration" - 1 AND m."InboxScope" = -7 AND NOT m."Done" AND m."FoundationKeptBy" IS NULL
        LIMIT 3
    ) live_job)))) IS TRUE))))
BEGIN SELECT RAISE(ABORT, 'Qualified actor journal requires the next running checkpoint revision'); END;

CREATE TRIGGER kernel_record_root_pending_outcome AFTER INSERT ON "Journal"
WHEN NEW."Entries" GLOB '{"Outcome":*' AND EXISTS (SELECT 1 FROM "Instances" i
    WHERE i."Id" = NEW."Instance" AND i."FoundationReference" IS NOT NULL)
BEGIN
    INSERT INTO "FoundationRootPendingOutcomes" ("Instance", "Partition", "Revision", "Position", "Entries")
    VALUES (NEW."Instance", NEW."Partition", NEW."Revision", NEW."Position", NEW."Entries");
END;

CREATE TRIGGER kernel_resolve_root_pending_outcome AFTER UPDATE OF "Revision" ON "Instances"
WHEN NEW."FoundationReference" IS NOT NULL AND NEW."Revision" IS DISTINCT FROM OLD."Revision"
BEGIN
    DELETE FROM "FoundationRootPendingOutcomes"
    WHERE "Instance" = NEW."Id" AND "Partition" = NEW."Partition" AND "Revision" = NEW."Revision"
        AND (("Entries" NOT GLOB '{"Outcome":"terminated",*' AND "Entries" NOT GLOB '{"Outcome":"protected",*'
                OR (NEW."Status" = CASE WHEN "Entries" GLOB '{"Outcome":"protected","Disposition":"discarded",*' THEN 2 ELSE 3 END
                    AND NOT NEW."Retired" AND NEW."FoundationParkAt" IS NULL AND NEW."FoundationTerminalRevision" = "Revision"))
            AND ("Entries" NOT GLOB '{"Outcome":"clearing",*' OR NEW."FoundationParkClearing" IS NOT NULL)AND ("Entries" NOT GLOB '{"Outcome":"clearing-stopped",*' OR
    NEW."Status" = 2 AND NOT NEW."Retired" AND NEW."FoundationParkAt" IS NOT NULL
    AND NEW."FoundationTerminalRevision" IS NULL AND NEW."FoundationParkClearing" IS NULL) AND ("Entries" NOT GLOB '{"Outcome":"terminated",*' OR NEW."Parent" IS NULL OR
    (NEW."FoundationParkJobResult" IS NULL AND NEW."FoundationParkLiveJob" IS NULL
        AND NOT EXISTS (SELECT 1 FROM "Messages" m WHERE m."Target" = NEW."Id" AND m."Partition" = NEW."Partition"
            AND m."InboxScope" = -7)
        AND NOT EXISTS (SELECT 1 FROM "FoundationProtectedTimedJobs" p WHERE p."Actor" = NEW."Id")))AND ("Entries" NOT GLOB '{"Outcome":"recovered",*' OR (NEW."Status" = 0 AND NOT NEW."Retired"
    AND NEW."FoundationParkAt" IS NULL AND NEW."FoundationParkRevision" IS NULL AND NEW."FoundationParkClearing" IS NULL))) IS TRUE;
END;

CREATE TRIGGER kernel_resolve_parked_child_job_outcome AFTER DELETE ON "FoundationProtectedTimedJobs"
WHEN OLD."InboxScope" = -7
BEGIN
    DELETE FROM "FoundationRootPendingOutcomes"
    WHERE "Instance" = OLD."Actor"
        AND EXISTS (SELECT 1 FROM "Instances" i
            WHERE i."Id" = OLD."Actor" AND i."Partition" = "FoundationRootPendingOutcomes"."Partition"
            AND i."Revision" = "FoundationRootPendingOutcomes"."Revision" AND (("FoundationRootPendingOutcomes"."Entries" NOT GLOB '{"Outcome":"terminated",*' AND "FoundationRootPendingOutcomes"."Entries" NOT GLOB '{"Outcome":"protected",*'
                OR (i."Status" = CASE WHEN "FoundationRootPendingOutcomes"."Entries" GLOB '{"Outcome":"protected","Disposition":"discarded",*' THEN 2 ELSE 3 END
                    AND NOT i."Retired" AND i."FoundationParkAt" IS NULL AND i."FoundationTerminalRevision" = "FoundationRootPendingOutcomes"."Revision"))
            AND ("FoundationRootPendingOutcomes"."Entries" NOT GLOB '{"Outcome":"clearing",*' OR i."FoundationParkClearing" IS NOT NULL)AND ("FoundationRootPendingOutcomes"."Entries" NOT GLOB '{"Outcome":"clearing-stopped",*' OR
    i."Status" = 2 AND NOT i."Retired" AND i."FoundationParkAt" IS NOT NULL
    AND i."FoundationTerminalRevision" IS NULL AND i."FoundationParkClearing" IS NULL) AND ("FoundationRootPendingOutcomes"."Entries" NOT GLOB '{"Outcome":"terminated",*' OR i."Parent" IS NULL OR
    (i."FoundationParkJobResult" IS NULL AND i."FoundationParkLiveJob" IS NULL
        AND NOT EXISTS (SELECT 1 FROM "Messages" m WHERE m."Target" = i."Id" AND m."Partition" = i."Partition"
            AND m."InboxScope" = -7)
        AND NOT EXISTS (SELECT 1 FROM "FoundationProtectedTimedJobs" p WHERE p."Actor" = i."Id")))AND ("FoundationRootPendingOutcomes"."Entries" NOT GLOB '{"Outcome":"recovered",*' OR (i."Status" = 0 AND NOT i."Retired"
    AND i."FoundationParkAt" IS NULL AND i."FoundationParkRevision" IS NULL AND i."FoundationParkClearing" IS NULL))) IS TRUE);
END;

CREATE TRIGGER kernel_require_first_root_outcome_bind AFTER UPDATE OF "FoundationReference" ON "Instances"
WHEN OLD."FoundationReference" IS NULL AND NEW."FoundationReference" IS NOT NULL
BEGIN SELECT RAISE(ABORT, 'An operator outcome entry requires the checkpoint write at its revision')
WHERE EXISTS (SELECT 1 FROM "Journal" j WHERE j."Instance" = NEW."Id" AND j."Entries" GLOB '{"Outcome":*'
    AND NOT ((j."Partition" = NEW."Partition" AND j."Revision" = NEW."Revision" AND (j."Entries" NOT GLOB '{"Outcome":"terminated",*' AND j."Entries" NOT GLOB '{"Outcome":"protected",*'
                OR (NEW."Status" = CASE WHEN j."Entries" GLOB '{"Outcome":"protected","Disposition":"discarded",*' THEN 2 ELSE 3 END
                    AND NOT NEW."Retired" AND NEW."FoundationParkAt" IS NULL AND NEW."FoundationTerminalRevision" = j."Revision"))
            AND (j."Entries" NOT GLOB '{"Outcome":"clearing",*' OR NEW."FoundationParkClearing" IS NOT NULL)AND (j."Entries" NOT GLOB '{"Outcome":"clearing-stopped",*' OR
    NEW."Status" = 2 AND NOT NEW."Retired" AND NEW."FoundationParkAt" IS NOT NULL
    AND NEW."FoundationTerminalRevision" IS NULL AND NEW."FoundationParkClearing" IS NULL) AND (j."Entries" NOT GLOB '{"Outcome":"terminated",*' OR NEW."Parent" IS NULL OR
    (NEW."FoundationParkJobResult" IS NULL AND NEW."FoundationParkLiveJob" IS NULL
        AND NOT EXISTS (SELECT 1 FROM "Messages" m WHERE m."Target" = NEW."Id" AND m."Partition" = NEW."Partition"
            AND m."InboxScope" = -7)
        AND NOT EXISTS (SELECT 1 FROM "FoundationProtectedTimedJobs" p WHERE p."Actor" = NEW."Id"))) AND j."Entries" NOT GLOB '{"Outcome":"recovered",*' ) IS TRUE)); END;

CREATE TRIGGER kernel_require_first_root_outcome_insert AFTER INSERT ON "Instances"
WHEN NEW."FoundationReference" IS NOT NULL
BEGIN SELECT RAISE(ABORT, 'An operator outcome entry requires the checkpoint write at its revision')
WHERE EXISTS (SELECT 1 FROM "Journal" j WHERE j."Instance" = NEW."Id" AND j."Entries" GLOB '{"Outcome":*'
    AND NOT ((j."Partition" = NEW."Partition" AND j."Revision" = NEW."Revision" AND (j."Entries" NOT GLOB '{"Outcome":"terminated",*' AND j."Entries" NOT GLOB '{"Outcome":"protected",*'
                OR (NEW."Status" = CASE WHEN j."Entries" GLOB '{"Outcome":"protected","Disposition":"discarded",*' THEN 2 ELSE 3 END
                    AND NOT NEW."Retired" AND NEW."FoundationParkAt" IS NULL AND NEW."FoundationTerminalRevision" = j."Revision"))
            AND (j."Entries" NOT GLOB '{"Outcome":"clearing",*' OR NEW."FoundationParkClearing" IS NOT NULL)AND (j."Entries" NOT GLOB '{"Outcome":"clearing-stopped",*' OR
    NEW."Status" = 2 AND NOT NEW."Retired" AND NEW."FoundationParkAt" IS NOT NULL
    AND NEW."FoundationTerminalRevision" IS NULL AND NEW."FoundationParkClearing" IS NULL) AND (j."Entries" NOT GLOB '{"Outcome":"terminated",*' OR NEW."Parent" IS NULL OR
    (NEW."FoundationParkJobResult" IS NULL AND NEW."FoundationParkLiveJob" IS NULL
        AND NOT EXISTS (SELECT 1 FROM "Messages" m WHERE m."Target" = NEW."Id" AND m."Partition" = NEW."Partition"
            AND m."InboxScope" = -7)
        AND NOT EXISTS (SELECT 1 FROM "FoundationProtectedTimedJobs" p WHERE p."Actor" = NEW."Id"))) AND j."Entries" NOT GLOB '{"Outcome":"recovered",*' ) IS TRUE)); END;

UPDATE "KernelStoreVersions" SET "JournalCodec" = 0 WHERE "Id" = 2;

PRAGMA foreign_keys = ON;
