#!/usr/bin/env python3
"""Exercise the destructive generator boundary in an isolated tree with recording tools."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


PROVIDERS = ("Sqlite", "SqlServer", "PostgreSql", "MySql")


class MigrationGeneratorTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory(prefix="elsa-migration-generator-")
        self.addCleanup(self.directory.cleanup)
        self.root = Path(self.directory.name)
        scripts = self.root / "tools/ef"
        scripts.mkdir(parents=True)
        shutil.copyfile(Path(__file__).with_name("generate-module-migrations.sh"), scripts / "generate-module-migrations.sh")
        (scripts / "strip-provider-calls.sh").write_text("#!/bin/bash\nexit 0\n")
        (self.root / "foundation/Secrets/src").mkdir(parents=True)
        self.originals = {}
        self.owners = {
            "Runtime": ("engine/src/Runtime/Persistence/Schema/EntityFrameworkCore",
                        "Elsa.Workflows.Runtime.Persistence.Schema.EntityFrameworkCore"),
            # Include Migrations/Migrations/<provider> so the project scan cannot stop at the context name.
            "Migrations": ("modules/Workflows/src/Design/Persistence/EntityFrameworkCore",
                           "Elsa.Workflows.Design.Persistence.EntityFrameworkCore"),
        }
        for module, (directory, assembly) in self.owners.items():
            base = self.root / directory
            base.mkdir(parents=True)
            (base / (assembly + ".csproj")).write_text("<Project />")
            for provider in PROVIDERS:
                migrations = base / "Migrations" / module / provider
                migrations.mkdir(parents=True)
                context = module + provider + "DbContext"
                owner = f"[DbContext(typeof({context}))]"
                for name, content in ((context + "ModelSnapshot.cs", owner),
                                      ("20260928040714_Initial.cs", "original migration"),
                                      ("20260928040714_Initial.Designer.cs", owner)):
                    path = migrations / name
                    path.write_text(content)
                    self.originals[path] = content
        shim = self.root / "shims"
        shim.mkdir()
        dotnet = shim / "dotnet"
        dotnet.write_text('''#!/bin/bash
set -eu
printf '%s\\n' "$*" >> "$ELSA_GENERATOR_TEST_LOG"
if [[ "$*" == "ef migrations add"* && -n "${ELSA_GENERATOR_FAIL:-}" ]]; then echo "the model could not be built"; exit 1; fi
if [[ "${1:-}" == "build" && "$*" == *DefaultItemExcludesInProjectFolder* ]]; then
  [[ "$BaseOutputPath" == bin/ef-regenerate/ && "$IntermediateOutputPath" == obj/ef-regenerate/* ]] || exit 1
fi
if [[ "${1:-}" == "build" && -n "${ELSA_BUILD_FAIL:-}" ]]; then exit 1; fi
if [[ "${1:-}" == "run" ]]; then
  for module in Runtime Migrations; do
    case "$module" in
      Runtime) assembly="$ELSA_GENERATOR_RUNTIME_OWNER";;
      *) assembly=Elsa.Workflows.Design.Persistence.EntityFrameworkCore;;
    esac
    for provider in Sqlite SqlServer PostgreSql MySql; do
      [[ "$module${provider}DbContext" != "${ELSA_MISSING_FACTORY:-}" ]] || continue
      printf '%s%sDbContext|%s|%s|Elsa.Test\\n' "$module" "$provider" "$provider" "$assembly"
    done
  done
fi
''')
        dotnet.chmod(0o755)
        factories = scripts / "Elsa.EntityFrameworkCore.Tooling/ModuleDesignTimeFactories.cs"
        factories.parent.mkdir()
        factories.write_text("".join(f"ModuleDesignTimeFactory<Elsa.{module}{provider}DbContext>\n"
                                     for module in self.owners for provider in PROVIDERS))
        # A context that the tooling cannot regenerate.
        unlisted = self.root / "modules/Other/src/Persistence/EntityFrameworkCore/Migrations/Other/Sqlite/OtherSqliteDbContextModelSnapshot.cs"
        unlisted.parent.mkdir(parents=True)
        unlisted.write_text("snapshot")
        self.originals[unlisted] = "snapshot"
        self.log = self.root / "calls.txt"
        self.environment = {**os.environ, "PATH": str(shim) + os.pathsep + os.environ["PATH"],
                            "ELSA_GENERATOR_RUNTIME_OWNER": self.owners["Runtime"][1],
                            "ELSA_GENERATOR_TEST_LOG": str(self.log)}

    def run_generator(self, *arguments):
        return subprocess.run(["bash", str(self.root / "tools/ef/generate-module-migrations.sh"), *arguments],
                              env=self.environment, capture_output=True, text=True, timeout=15)

    def assert_preserved(self, paths=None):
        for path in paths or self.originals:
            self.assertTrue(path.is_file(), str(path))
            self.assertEqual(self.originals[path], path.read_text())

    def additions(self):
        return [line for line in self.log.read_text().splitlines() if line.startswith("ef migrations add")]

    def test_regeneration_replaces_only_the_matching_sets(self):
        result = self.run_generator("Runtime.*DbContext")
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertIn("DefaultItemExcludesInProjectFolder=Migrations/*/*/*.cs", self.log.read_text())
        self.assertEqual(4, len(self.additions()))
        self.assertTrue(all("migrations add Initial --context Runtime" in line for line in self.additions()))
        runtime = [path for path in self.originals if "Runtime" in path.parts]
        self.assertFalse(any(path.exists() for path in runtime))
        self.assert_preserved([path for path in self.originals if path not in runtime])

    def test_regeneration_without_a_filter_replaces_every_set_the_tooling_lists(self):
        result = self.run_generator()
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertEqual(8, len(self.additions()))
        kept = [path for path in self.originals if path.exists()]
        self.assertEqual(["OtherSqliteDbContextModelSnapshot.cs"], [path.name for path in kept])

    def test_a_commented_out_factory_cannot_authorize_removing_a_set(self):
        context = "MigrationsMySqlDbContext"
        factories = self.root / "tools/ef/Elsa.EntityFrameworkCore.Tooling/ModuleDesignTimeFactories.cs"
        factories.write_text(factories.read_text().replace(f"ModuleDesignTimeFactory<Elsa.{context}>",
                                                            f"// ModuleDesignTimeFactory<Elsa.{context}>"))
        self.environment["ELSA_MISSING_FACTORY"] = context
        result = self.run_generator(context)
        self.assertEqual(2, result.returncode)
        self.assertFalse(self.additions())
        self.assert_preserved()

    def test_a_failed_tooling_build_leaves_every_set_intact(self):
        self.environment["ELSA_BUILD_FAIL"] = "1"
        result = self.run_generator()
        self.assertNotEqual(0, result.returncode)
        self.assertFalse(self.additions())
        self.assert_preserved()

    def test_a_non_migration_source_with_an_underscore_is_ignored(self):
        directory, _ = self.owners["Runtime"]
        path = self.root / directory / "Configurations/WorkflowEntity_Mapping.cs"
        path.parent.mkdir()
        path.write_text("class WorkflowEntity_Mapping {}")
        result = self.run_generator("RuntimeMySqlDbContext")
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertEqual("class WorkflowEntity_Mapping {}", path.read_text())

    def test_an_anchored_filter_rebuilds_the_same_context_it_clears(self):
        selected = [path for path in self.originals if "Runtime" in path.parts and "MySql" in path.parts]
        note = selected[0].with_name("README.md")
        note.write_text("provider notes")
        result = self.run_generator("^RuntimeMySqlDbContext$")
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        addition, = self.additions()
        self.assertIn("migrations add Initial --context RuntimeMySqlDbContext ", addition)
        self.assertFalse(any(path.exists() for path in selected))
        self.assert_preserved([path for path in self.originals if path not in selected])
        self.assertEqual("provider notes", note.read_text())

    def test_a_partial_context_name_does_not_select_a_provider(self):
        result = self.run_generator("MySql")
        self.assertEqual(2, result.returncode)
        self.assertIn("No module context matches", result.stderr)
        self.assertFalse(self.additions())
        self.assert_preserved()

    def test_a_failed_snapshot_scan_leaves_the_sets_it_found_intact(self):
        snapshot = next(path for path in self.originals if path.name.endswith("ModelSnapshot.cs"))
        scan = self.root / "shims/find"
        scan.write_text(f"""#!/bin/bash
if [[ "$1" == "engine/src" && "$*" == *ModelSnapshot.cs* ]]; then
  echo "{snapshot.relative_to(self.root)}"
  exit 1
fi
exec "{shutil.which('find')}" "$@"
""")
        scan.chmod(0o755)
        result = self.run_generator()
        self.assertNotEqual(0, result.returncode)
        self.assertFalse(self.additions())
        self.assert_preserved()

    def test_an_incremental_migration_blocks_regeneration_before_any_provider_is_cleared(self):
        self.assert_upgrade_preserved("Migrations/Migrations/MySql")

    def test_a_nested_migration_also_protects_the_initial_migration(self):
        self.assert_upgrade_preserved("Migrations/Migrations/MySql/Upgrades")

    def test_a_migration_generated_elsewhere_in_the_project_protects_its_context(self):
        self.assert_upgrade_preserved("Upgrades")

    def test_an_unrecognized_designer_outside_the_set_prevents_regeneration(self):
        self.assert_upgrade_preserved("Upgrades", "[DbContextAttribute(\n    typeof(MigrationsMySqlDbContext))]",
                                      "Cannot identify the context")

    def test_a_missing_snapshot_blocks_regeneration_of_other_selected_contexts(self):
        snapshot = next(path for path in self.originals if path.name == "MigrationsMySqlDbContextModelSnapshot.cs")
        snapshot.unlink()
        del self.originals[snapshot]
        self.assert_regeneration_refused()

    def test_the_same_context_in_two_projects_cannot_be_regenerated(self):
        duplicate = self.root / "modules/Copy/src/Persistence/EntityFrameworkCore/Migrations/Migrations/MySql"
        duplicate.mkdir(parents=True)
        for path, content in list(self.originals.items()):
            if path.parent.parent.name == "Migrations" and path.parent.name == "MySql":
                copy = duplicate / path.name
                copy.write_text(content)
                self.originals[copy] = content
        self.assert_regeneration_refused()

    def test_an_archived_set_is_not_a_regeneration_target(self):
        directory, _ = self.owners["Migrations"]
        source = self.root / directory / "Migrations/Migrations/MySql"
        archive = self.root / directory / "Migrations/Archive/Migrations/MySql"
        archive.parent.mkdir(parents=True)
        source.rename(archive)
        self.originals = {archive / path.name if path.parent == source else path: content
                          for path, content in self.originals.items()}
        self.assert_regeneration_refused()

    def test_a_second_snapshot_outside_the_migrations_folder_is_ambiguous(self):
        self.assert_stray_file_refused("MigrationsMySqlDbContextModelSnapshot.cs",
                                       "[DbContext(typeof(MigrationsMySqlDbContext))]", "MigrationsMySqlDbContext")

    def test_a_renamed_snapshot_still_identifies_its_context(self):
        self.assert_stray_file_refused("BackupModelSnapshot.cs",
                                       "[DbContext(typeof(MigrationsMySqlDbContext))]", "MigrationsMySqlDbContext")

    def test_an_upgrade_without_its_designer_blocks_regeneration(self):
        self.assert_stray_file_refused("20261002010101_UpdateModelSnapshot.cs", "existing change",
                                       "20261002010101_UpdateModelSnapshot.cs")

    def assert_stray_file_refused(self, name, content, message):
        directory, _ = self.owners["Migrations"]
        path = self.root / directory / "Upgrades" / name
        path.parent.mkdir()
        path.write_text(content)
        self.originals[path] = content
        self.assert_regeneration_refused(message)

    def test_the_initial_designer_must_belong_to_the_selected_snapshot(self):
        designer = next(path for path in self.originals if path.parent.parent.name == "Migrations"
                        and "MySql" in path.parts and path.name.endswith(".Designer.cs"))
        designer.write_text("[DbContext(typeof(AnotherDbContext))]")
        self.originals[designer] = designer.read_text()
        self.assert_regeneration_refused()

    def assert_upgrade_preserved(self, subdirectory, owner="[DbContext(typeof(MigrationsMySqlDbContext))]",
                                 message="MigrationsMySqlDbContext"):
        directory, _ = self.owners["Migrations"]
        folder = self.root / directory / subdirectory
        folder.mkdir(exist_ok=True)
        for suffix in (".cs", ".Designer.cs"):
            path = folder / ("20261002010101_Upgrade" + suffix)
            path.write_text(owner if suffix == ".Designer.cs" else "existing change")
            self.originals[path] = path.read_text()
        self.assert_regeneration_refused(message)

    def assert_regeneration_refused(self, message="MigrationsMySqlDbContext"):
        result = self.run_generator("Runtime.*DbContext|MigrationsMySqlDbContext")
        self.assertNotEqual(0, result.returncode)
        self.assertIn(message, result.stderr)
        self.assertFalse(self.additions())
        self.assert_preserved()

    def test_an_added_migration_targets_only_the_matching_contexts_and_deletes_nothing(self):
        result = self.run_generator("--add", "NextAddition", "Migrations.*DbContext")
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assert_preserved()
        self.assertNotIn("DefaultItemExcludesInProjectFolder", self.log.read_text())
        additions = self.additions()
        self.assertEqual(4, len(additions))
        directory, assembly = self.owners["Migrations"]
        for line in additions:
            self.assertIn("migrations add NextAddition --context Migrations", line)
            self.assertIn(f"--project {directory}/{assembly}.csproj", line)
            self.assertIn("--startup-project tools/ef/Elsa.EntityFrameworkCore.Tooling/", line)

    def test_invalid_arguments_refuse_before_invoking_any_tool(self):
        for arguments in (("--add",), ("--add", "Next"), ("--add", "Initial", ".*"), ("--add", "../escape", ".*"),
                          ("--add", "", ".*"), ("--runtime-incremental",), ("Runtime.*", "Secrets.*"),
                          ("",), ("--add", "Next", ""), ("[",), ("Foo)|(.*",), ("--add", "Next", "Foo)|(.*")):
            result = self.run_generator(*arguments)
            self.assertEqual(2, result.returncode, arguments)
            self.assertFalse(self.log.exists())
            self.assert_preserved()

    def test_a_failing_tool_stops_the_run_and_shows_what_it_wrote(self):
        self.environment["ELSA_GENERATOR_FAIL"] = "1"
        result = self.run_generator("Runtime.*DbContext")
        self.assertNotEqual(0, result.returncode)
        self.assertIn("the model could not be built", result.stderr)
        self.assertEqual(1, len(self.additions()))


if __name__ == "__main__":
    unittest.main()
