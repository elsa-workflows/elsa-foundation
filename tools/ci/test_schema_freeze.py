import unittest

from schema_freeze import find_changes, is_migration

FOLDER = "modules/Sample/src/Persistence/EntityFrameworkCore/Migrations/Sample/PostgreSql/"
INITIAL = f"{FOLDER}20261226000000_Initial.cs"
SNAPSHOT = f"{FOLDER}SamplePostgreSqlDbContextModelSnapshot.cs"


def migration(table="Orders", namespace="Elsa.Sample", context="SamplePostgreSqlDbContext"):
    return f"""using {namespace};

namespace {namespace}.Migrations
{{
    [DbContext(typeof({context}))]
    [Migration("20261226000000_Initial")]
    partial class {context}ModelSnapshot : ModelSnapshot
    {{
        migrationBuilder.CreateTable(name: "{table}");
    }}
}}
"""


class SchemaFreezeTests(unittest.TestCase):
    base = {INITIAL: migration(), SNAPSHOT: migration("Snapshot")}

    def changed(self, head):
        return [path for path, _ in find_changes(self.base, head)]

    def test_an_untouched_schema_passes(self):
        self.assertEqual([], self.changed(self.base))

    def test_an_edited_file_fails(self):
        self.assertEqual([SNAPSHOT], self.changed({**self.base, SNAPSHOT: migration("Renamed")}))

    def test_an_added_migration_fails(self):
        added = f"{FOLDER}20270101000000_AddColumn.cs"
        self.assertEqual([added], self.changed({**self.base, added: migration("Customers")}))

    def test_a_deleted_migration_fails(self):
        self.assertEqual([INITIAL], self.changed({SNAPSHOT: self.base[SNAPSHOT]}))

    def test_a_regenerated_migration_fails_under_its_old_and_new_name(self):
        regenerated = INITIAL.replace("20261226", "20270101")
        head = {regenerated: migration().replace("20261226", "20270101"), SNAPSHOT: self.base[SNAPSHOT]}
        self.assertEqual([INITIAL, regenerated], self.changed(head))

    def test_a_removed_using_passes(self):
        self.assertEqual([], self.changed({**self.base, INITIAL: self.base[INITIAL].replace("using Elsa.Sample;\n", "")}))

    def test_an_operation_beside_a_name_fails(self):
        hidden = self.base[INITIAL].replace("using Elsa.Sample;", 'using Elsa.Sample; migrationBuilder.DropTable("Orders");')
        self.assertEqual([INITIAL], self.changed({**self.base, INITIAL: hidden}))

    def test_a_moved_module_and_a_renamed_context_pass(self):
        renamed = {"namespace": "Elsa.Renamed", "context": "RenamedPostgreSqlDbContext"}
        self.assertEqual([], self.changed({INITIAL.replace("Sample", "Renamed"): migration(**renamed),
                                           SNAPSHOT.replace("Sample", "Renamed"): migration("Snapshot", **renamed)}))


class ScopeTests(unittest.TestCase):
    def test_a_product_migration_counts(self):
        self.assertTrue(is_migration(SNAPSHOT))
        self.assertTrue(is_migration("modules/Identity/src/OpenIddict/EntityFrameworkCore/Sqlite/Migrations/20261226000000_Initial.cs"))

    def test_a_test_migration_does_not_count(self):
        self.assertFalse(is_migration("foundation/Cluster/tests/Fixtures/MigratingModule/Migrations/V1/20261226000000_Initial.cs"))
        self.assertFalse(is_migration("hosts/tests/Cli/Fixtures/Widgets/Migrations/20261226000000_Initial.cs"))

    def test_a_preview_module_does_not_count(self):
        self.assertFalse(is_migration("modules/PacedCalls/src/Persistence/EntityFrameworkCore/Migrations/PacedCalls/Sqlite/20261230000000_Initial.cs"))

    def test_other_code_does_not_count(self):
        self.assertFalse(is_migration("foundation/Persistence/src/EntityFrameworkCore/EfModuleMigrator.cs"))


if __name__ == "__main__":
    unittest.main()
