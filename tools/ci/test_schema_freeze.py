from itertools import product
import unittest

from schema_freeze import find_changes, is_migration

FOLDER = "modules/Sample/src/Persistence/EntityFrameworkCore/Migrations/Sample/PostgreSql/"
INITIAL = f"{FOLDER}20261226000000_Initial.cs"
SNAPSHOT = f"{FOLDER}SamplePostgreSqlDbContextModelSnapshot.cs"


def check_schema(base, head, *, frozen):
    """Supply the containing project for fixtures that only show migration files."""
    project = {"modules/Fixture.csproj": ""}
    return find_changes(project | base, project | head, frozen=frozen)


def migration(table="Orders", namespace="Elsa.Sample", context="SamplePostgreSqlDbContext"):
    attribute = '[Migration("20261226000000_Initial")]' if table == "Designer" else ""
    return f"""using {namespace};

namespace {namespace}.Migrations
{{
    [DbContext(typeof({context}))]
    {attribute}
    partial class {context}ModelSnapshot : ModelSnapshot
    {{
        migrationBuilder.CreateTable(name: "{table}");
    }}
}}
"""


DESIGNER = INITIAL.replace(".cs", ".Designer.cs")
BASE = {INITIAL: migration(), DESIGNER: migration("Designer"), SNAPSHOT: migration("Snapshot")}


class SchemaFreezeTests(unittest.TestCase):
    def changed(self, head):
        return [path for path, _ in check_schema(BASE, head, frozen=True)]

    def test_an_untouched_schema_passes(self):
        self.assertEqual([], self.changed(BASE))

    def test_an_edited_file_fails(self):
        self.assertEqual([SNAPSHOT], self.changed({**BASE, SNAPSHOT: migration("Renamed")}))

    def test_an_added_migration_fails(self):
        added = f"{FOLDER}20270101000000_AddColumn.cs"
        self.assertEqual([added], self.changed({**BASE, added: migration("Customers")}))

    def test_a_deleted_migration_fails(self):
        self.assertEqual([INITIAL], self.changed({SNAPSHOT: BASE[SNAPSHOT], DESIGNER: BASE[DESIGNER]}))

    def test_a_regenerated_migration_fails_under_its_old_and_new_name(self):
        head = {path.replace("20261226", "20270101"): text.replace("20261226", "20270101")
                for path, text in BASE.items()}
        self.assertEqual(sorted(BASE.keys() ^ head.keys()), self.changed(head))

    def test_a_removed_using_passes(self):
        self.assertEqual([], self.changed({**BASE, INITIAL: BASE[INITIAL].replace("using Elsa.Sample;\n", "")}))

    def test_an_operation_beside_a_name_fails(self):
        hidden = BASE[INITIAL].replace("using Elsa.Sample;", 'using Elsa.Sample; migrationBuilder.DropTable("Orders");')
        self.assertEqual([INITIAL], self.changed({**BASE, INITIAL: hidden}))

    def test_migrations_can_move_through_another_modules_old_folder(self):
        second = {path.replace("Sample", "Two"): text.replace("Sample", "Two") for path, text in BASE.items()}
        third = {path.replace("Two", "Three"): text for path, text in second.items()}
        old = {**BASE, **second}
        moved = {**{path.replace("Sample", "Two"): text for path, text in BASE.items()}, **third}
        self.assertEqual([], check_schema(old, moved, frozen=True))

    def test_a_moved_module_and_a_renamed_context_pass(self):
        renamed = {"namespace": "Elsa.Renamed", "context": "RenamedPostgreSqlDbContext"}
        self.assertEqual([], self.changed({INITIAL.replace("Sample", "Renamed"): migration(**renamed),
                                           DESIGNER.replace("Sample", "Renamed"): migration("Designer", **renamed),
                                           SNAPSHOT.replace("Sample", "Renamed"): migration("Snapshot", **renamed)}))


NOTE = "foundation/Persistence/tests/EntityFrameworkCore/Migrations/Tests/StoredData/Changes/orders.md"
REGENERATED = INITIAL.replace("20261226", "20261231")


def change_note(folder=FOLDER, impact="Recreate"):
    return f"""## What changes and why

Index open orders to avoid scanning completed orders.

## What happens to stored data

- {impact} `{folder.rstrip("/")}`
"""


def initial_files(stem):
    return {f"{stem}.cs": 'migrationBuilder.CreateTable(name: "OpenOrders");',
            f"{stem}.Designer.cs": f'[DbContext(typeof(SamplePostgreSqlDbContext))]\n[Migration("{stem.split("/")[-1]}")]',
            SNAPSHOT: migration("NewSnapshot")}


class SchemaReviewTests(unittest.TestCase):
    updated = initial_files(REGENERATED.removesuffix(".cs"))

    def test_renaming_an_old_note_cannot_explain_a_new_change(self):
        old = {**BASE, NOTE: change_note()}
        head = {**self.updated, NOTE.replace("orders.md", "other.md"): change_note()}
        self.assertTrue(check_schema(old, head, frozen=False))

    def test_moving_a_context_cannot_hide_a_changed_initial_with_the_same_id(self):
        destination = FOLDER.replace("modules/Sample/", "modules/Other/")
        moved = {path.replace(FOLDER, destination): text.replace("OpenOrders", "AllOrders")
                 for path, text in self.updated.items()}
        moved[NOTE] = change_note() + f"- New `{destination.rstrip('/')}`"
        self.assertTrue(check_schema(self.updated, moved, frozen=False))

    def test_a_provider_cannot_lose_its_only_initial(self):
        head = {SNAPSHOT: self.updated[SNAPSHOT], NOTE: change_note()}
        self.assertTrue(check_schema(self.updated, head, frozen=False))

    def test_a_recreation_note_cannot_remove_a_whole_provider(self):
        self.assertTrue(check_schema(self.updated, {NOTE: change_note()}, frozen=False))

    def test_moving_a_provider_into_a_deleted_providers_folder_cannot_hide_the_deletion(self):
        other = FOLDER.replace("PostgreSql", "Sqlite")
        moved = {path.replace(FOLDER, other): text.replace("PostgreSql", "Sqlite")
                 for path, text in self.updated.items()}
        old = {**initial_files(INITIAL.removesuffix(".cs")), **moved}
        head = {path.replace(other, FOLDER): text for path, text in moved.items()}
        self.assertTrue(check_schema(old, {**head, NOTE: change_note()}, frozen=False))

    def test_changing_only_the_designer_context_is_not_a_rename(self):
        old = self.updated
        head = {path: text.replace("SamplePostgreSqlDbContext", "OtherDbContext") if path.endswith(".Designer.cs") else text
                for path, text in old.items()}
        for frozen in (False, True):
            with self.subTest(frozen=frozen):
                self.assertTrue(check_schema(old, head, frozen=frozen))

    def test_contexts_cannot_swap_applied_ids_even_when_their_folders_move(self):
        def sqlite(files):
            return {path.replace("PostgreSql", "Sqlite"): text.replace("PostgreSql", "Sqlite")
                    for path, text in files.items()}

        earlier = initial_files(INITIAL.removesuffix(".cs"))
        before = {**earlier, **sqlite(self.updated)}
        swapped = {**self.updated, **sqlite(earlier)}
        for module, context, frozen in product(("Sample", "Other"), ("Sample", "Renamed"), (False, True)):
            for files, expect_changes in ((before, False), (swapped, True)):
                head = {f"modules/{module}/" + path.removeprefix("modules/Sample/").replace("Sample", context):
                        text.replace("Sample", context) for path, text in files.items()}
                with self.subTest(frozen=frozen, module=module, context=context, swapped=expect_changes):
                    self.assertEqual(expect_changes, bool(check_schema(before, head, frozen=frozen)))

    def test_a_shared_context_keeps_each_projects_own_id_when_folders_or_projects_move(self):
        def in_project(files, name, move_folder=False, move_project=False):
            project = f"modules/{name}/src/"
            target = project + "Persistence/Migrations/" + ("Orders/" if move_folder else "") + "PostgreSql/"
            manifest = project + ("" if move_project else "Persistence/") + "Store.csproj"
            return {manifest: "", **{path.replace(FOLDER, target): text for path, text in files.items()}}

        earlier = initial_files(INITIAL.removesuffix(".cs"))
        before = {**in_project(earlier, "A"), **in_project(self.updated, "B")}
        renamed_files = {path.replace("SamplePostgreSqlDbContext", "OrdersContext"):
                         text.replace("SamplePostgreSqlDbContext", "OrdersContext") for path, text in earlier.items()}
        ambiguous = {**in_project(self.updated, "C"), **in_project(earlier, "D")}
        for frozen in (False, True):
            with self.subTest(frozen=frozen):
                self.assertTrue(check_schema(before, ambiguous, frozen=frozen))

        for move in ({"move_folder": True}, {"move_project": True}, {"move_folder": True, "move_project": True}):
            moved = {**in_project(earlier, "A", **move), **in_project(self.updated, "B", **move)}
            renamed = {**in_project(renamed_files, "A", **move), **in_project(self.updated, "B", **move)}
            swapped = {**in_project(self.updated, "A", **move), **in_project(earlier, "B", **move)}
            for frozen in (False, True):
                with self.subTest(frozen=frozen, move=move):
                    self.assertEqual([], check_schema(before, moved, frozen=frozen))
                    self.assertEqual([], check_schema(before, renamed, frozen=frozen))
                    self.assertTrue(check_schema(before, swapped, frozen=frozen))

    def test_a_project_move_cannot_leave_its_migrations_outside_the_build(self):
        folder = FOLDER.split("/Migrations")[0]
        before = {**self.updated, folder + "/Store.csproj": ""}
        after = {**self.updated, folder + "/Source/Store.csproj": ""}
        for frozen in (False, True):
            with self.subTest(frozen=frozen):
                self.assertTrue(find_changes(before, after, frozen=frozen))

    def test_a_second_initial_is_not_a_replacement(self):
        old = initial_files(INITIAL.removesuffix(".cs"))
        self.assertTrue(check_schema(old, {**old, **self.updated, NOTE: change_note()}, frozen=False))

    def test_a_whole_folder_can_move_but_the_pair_cannot_leave_its_snapshot_behind(self):
        moved = {path.replace("modules/Sample/", "modules/Other/"): text
                 for path, text in self.updated.items()}
        self.assertEqual([], check_schema(self.updated, moved, frozen=False))
        moved[SNAPSHOT] = moved.pop(SNAPSHOT.replace("modules/Sample/", "modules/Other/"))
        self.assertTrue(check_schema(self.updated, moved, frozen=False))

    def test_swapping_operations_without_their_designers_is_not_a_move(self):
        other = INITIAL.replace("PostgreSql", "Sqlite")
        old = {**self.updated, other: migration("WaitingCustomers"),
               other.replace(".cs", ".Designer.cs"): '[Migration("20261226000000_Initial")]',
               SNAPSHOT.replace("PostgreSql", "Sqlite"): migration("SecondSnapshot")}
        head = {**old, REGENERATED: old[other], other: old[REGENERATED]}
        for frozen in (False, True):
            with self.subTest(frozen=frozen):
                self.assertTrue(check_schema(old, head, frozen=frozen))

    def test_a_second_folder_cannot_add_another_initial_for_the_same_context(self):
        old = initial_files(INITIAL.removesuffix(".cs"))
        destination = FOLDER + "Other/"
        for name in ("SamplePostgreSqlDbContext", " SamplePostgreSqlDbContext ", "global::Elsa.Sample.SamplePostgreSqlDbContext"):
            with self.subTest(name=name):
                copy = {path.replace(FOLDER, destination): text.replace("SamplePostgreSqlDbContext", name)
                        for path, text in self.updated.items()}
                head = {**old, **copy, NOTE: change_note(destination, "New")}
                self.assertTrue(check_schema(old, head, frozen=False))

    def test_a_second_migration_tree_in_the_same_project_is_not_a_new_provider(self):
        project = FOLDER.split("/Migrations")[0]
        old = {**initial_files(INITIAL.removesuffix(".cs")), project + "/Store.csproj": ""}
        destination = FOLDER.replace("/Migrations/", "/Feature/Migrations/")
        copy = {path.replace(FOLDER, destination): text for path, text in self.updated.items()}
        head = {**old, **copy, NOTE: change_note(destination, "New")}
        self.assertTrue(check_schema(old, head, frozen=False))

    def test_moving_a_context_into_a_project_with_the_same_context_is_rejected_even_when_frozen(self):
        project = FOLDER.split("/Migrations")[0]
        other = FOLDER.replace("modules/Sample/", "modules/Other/")
        projects = {project + "/Store.csproj": "", other.split("/Migrations")[0] + "/Other.csproj": ""}
        old = {**projects, **initial_files(INITIAL.removesuffix(".cs")),
               **{path.replace(FOLDER, other): text for path, text in self.updated.items()}}
        head = {path.replace(other, FOLDER + "Extra/"): text for path, text in old.items()}
        for frozen in (False, True):
            with self.subTest(frozen=frozen):
                self.assertEqual([], check_schema(old, old, frozen=frozen))
                self.assertTrue(check_schema(old, head, frozen=frozen))

    def test_the_snapshot_and_designer_must_belong_to_the_same_context(self):
        head = {**self.updated, SNAPSHOT: migration(context="OtherDbContext"), NOTE: change_note(impact="New")}
        self.assertTrue(check_schema({}, head, frozen=False))

    def test_equal_short_names_cannot_hide_a_mismatched_snapshot(self):
        head = {path: text.replace("SamplePostgreSqlDbContext", "global::Billing.StoreContext")
                for path, text in self.updated.items()}
        head[SNAPSHOT] = migration(context="global::Orders.StoreContext")
        head[NOTE] = change_note(impact="New")
        self.assertTrue(check_schema({}, head, frozen=False))

    def test_distinct_qualified_contexts_can_share_a_project(self):
        other = FOLDER + "Other/"
        first = {path: text.replace("SamplePostgreSqlDbContext", "global::Billing.StoreContext")
                 for path, text in self.updated.items()}
        second = {path.replace(FOLDER, other): text.replace("Billing.", "Orders.") for path, text in first.items()}
        tree = {**first, **second, FOLDER.split("/Migrations")[0] + "/Store.csproj": ""}
        self.assertEqual([], check_schema(tree, tree, frozen=True))

    def test_a_file_rename_does_not_change_the_id_already_applied_by_ef(self):
        old = {path.replace("20261231", "20261228"): text for path, text in self.updated.items()}
        head = {**self.updated, REGENERATED: migration("DifferentTable"), NOTE: change_note()}
        self.assertTrue(check_schema(old, head, frozen=False))

    def test_the_new_designer_must_declare_the_regenerated_id(self):
        designer = REGENERATED.replace(".cs", ".Designer.cs")
        stale = self.updated[designer].replace("20261231", "20261226")
        head = {**self.updated, designer: stale, NOTE: change_note()}
        self.assertTrue(check_schema(BASE, head, frozen=False))

    def test_a_new_note_covers_the_provider_whose_initial_was_regenerated(self):
        self.assertEqual([], check_schema(BASE, {**self.updated, NOTE: change_note()}, frozen=False))

    def test_a_note_for_one_provider_does_not_cover_another(self):
        other = {path.replace("PostgreSql", "MySql"): text.replace("PostgreSql", "MySql")
                 for path, text in self.updated.items()}
        head = {**self.updated, **other, NOTE: change_note()}
        self.assertEqual(sorted(other), [path for path, _ in check_schema(BASE, head, frozen=False)])

    def test_a_new_provider_does_not_require_a_reset(self):
        self.assertEqual([], check_schema({}, {**self.updated, NOTE: change_note(impact="New")}, frozen=False))

    def test_an_existing_provider_cannot_be_declared_new(self):
        self.assertTrue(check_schema(BASE, {**self.updated, NOTE: change_note(impact="New")}, frozen=False))

    def test_reusing_an_old_note_or_omitting_the_reason_does_not_explain_a_change(self):
        self.assertTrue(check_schema({**BASE, NOTE: "old"}, {**self.updated, NOTE: change_note()}, frozen=False))
        no_reason = change_note().replace("Index open orders to avoid scanning completed orders.", "")
        self.assertTrue(check_schema(BASE, {**self.updated, NOTE: no_reason}, frozen=False))

    def test_a_note_cannot_authorize_an_edit_under_the_old_migration_id(self):
        head = {**initial_files(INITIAL.removesuffix(".cs")), NOTE: change_note()}
        self.assertTrue(check_schema(BASE, head, frozen=False))

    def test_an_extra_migration_inside_an_initial_file_is_not_a_single_initial(self):
        for path, attribute in product(self.updated, ("Migration", "MigrationAttribute")):
            extra = f"""
[DbContext(typeof(SamplePostgreSqlDbContext))]
[{attribute}("20261231000001_Extra")] // second migration
public class Extra : Migration {{ }}
"""
            with self.subTest(path=path, attribute=attribute):
                head = {**self.updated, path: self.updated[path] + extra, NOTE: change_note()}
                self.assertTrue(check_schema(BASE, head, frozen=False))

    def test_a_note_cannot_authorize_an_incremental_migration(self):
        head = {**BASE, FOLDER + "20261231000000_Extra.cs": migration("Extra"), NOTE: change_note()}
        self.assertTrue(check_schema(BASE, head, frozen=False))

    def test_a_provider_list_in_the_rationale_cannot_replace_the_impact_statement(self):
        misplaced = change_note().replace("## What happens to stored data", "") + "\n## What happens to stored data\nNone."
        self.assertTrue(check_schema(BASE, {**self.updated, NOTE: misplaced}, frozen=False))

    def test_a_note_cannot_override_the_freeze(self):
        self.assertTrue(check_schema(BASE, {**self.updated, NOTE: change_note()}, frozen=True))

    def test_copying_a_migration_to_another_provider_is_not_a_move(self):
        copied = INITIAL.replace("PostgreSql", "MySql")
        head = {**BASE, copied: BASE[INITIAL]}
        self.assertEqual([copied], [path for path, _ in check_schema(BASE, head, frozen=True)])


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
