"""Two real Git revisions. The checkout can differ from either one."""
import contextlib
import io
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest import mock

import backend_coverage as coverage


TEST_PROJECT = '<Project><ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" /></ItemGroup></Project>'
CORE = "modules/Orders/src/Core/Orders.csproj"
ACTORS = "foundation/Actors/src/Actors.csproj"
ENGINE = "engine/src/Runtime/Runtime.csproj"
SHARED = "tests/Shared/Shared.csproj"
STUDIO = "modules/Orders/studio/Orders.Studio.csproj"
FIRST = "modules/Orders/src/Old/Old.csproj"
SECOND = "engine/tests/New/New.Tests.csproj"


def solution(*paths):
    return '<Solution>' + ''.join(f'<Project Path="{path}" />' for path in paths) + '</Solution>'


class InventoryTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.enterContext(contextlib.chdir(directory.name))
        self.git("init", "--quiet")
        manifest = {"schema": 1, "projects": [{"project": SHARED, "tier": "pr"}],
                    "splits": {}, "shards": {}, "containerSuites": [], "quarantine": []}
        self.base = self.commit({
            "Elsa.Server.slnx": solution(CORE, ACTORS, ENGINE, SHARED),
            "studio/Elsa.Studio.slnx": solution("../" + STUDIO),
            "tools/ci/test-tiers.json": json.dumps(manifest),
            CORE: "<Project/>", ENGINE: "<Project/>", ACTORS: "<Project/>", SHARED: TEST_PROJECT,
            STUDIO: '<Project><ItemGroup><ProjectReference Include="../src/Core/Orders.csproj" /></ItemGroup></Project>',
            "studio/pnpm-workspace.yaml": 'packages:\n  - "ui"\n  - "../modules/*/studio/Client"\n',
            "studio/ui/package.json": '{"name":"@elsa/ui"}',
            FIRST: "<Project/>", "hosts/src/Host.cs": "", "samples/Example.cs": "",
            "modules/Orders/src/Core/Order.cs": "class Order { }",
            "engine/src/Runtime/Generated/State.g.cs": "", "tests/Fixtures/Orders/Order.cs": "",
            "modules/Orders/src/Core/Migrations/20261201010101_First.cs": "",
            "engine/src/Runtime/Migrations/ReadMigration.cs": "",
            "e2e-tests/orders/check.sh": "", "tools/check.py": "", "other/verify.ps1": "",
        })
        self.head = self.commit({SECOND: TEST_PROJECT, "modules/Orders/src/Core/Order.cs": "record Order();"})

    @staticmethod
    def git(*args):
        return subprocess.check_output(["git", "-c", "user.name=Inventory fixture",
                                        "-c", "user.email=fixture@example.invalid", *args], text=True).strip()

    def commit(self, files):
        for name, content in files.items():
            path = Path(name)
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(content)
        self.git("add", ".")
        self.git("commit", "--quiet", "-m", "Fixture")
        return self.git("rev-parse", "HEAD")

    def test_inventory_uses_both_solutions_and_retains_unlisted_projects(self):
        Path("Elsa.Server.slnx").write_text("<not-committed>")
        report = coverage.inventory(self.head)
        self.assertEqual({CORE, ACTORS, ENGINE, SHARED, STUDIO, FIRST, SECOND}, set(report["projects"]))
        self.assertEqual("studio", report["projects"][STUDIO]["solution"])
        self.assertEqual("pr", report["projects"][SHARED]["tier"])
        self.assertEqual({FIRST, SECOND}, {item["path"] for item in report["findings"]})
        self.assertEqual({"missing-tier", "outside-solution"},
                         {item["rule"] for item in report["findings"] if item["path"] == SECOND})
        self.assertEqual(self.git("ls-tree", "-r", "--name-only", self.head).splitlines(),
                         list(report["files"]))

    def test_nonproject_sources_and_generated_files_stay_visible(self):
        files = coverage.inventory(self.head)["files"]
        for path, kind in [
            ("e2e-tests/orders/check.sh", "test"), ("tools/check.py", "tool"),
            ("other/verify.ps1", "source"), ("tests/Fixtures/Orders/Order.cs", "fixture"),
            ("engine/src/Runtime/Generated/State.g.cs", "generated"),
            ("modules/Orders/src/Core/Migrations/20261201010101_First.cs", "migration"),
            ("engine/src/Runtime/Migrations/ReadMigration.cs", "source"),
        ]:
            with self.subTest(path=path):
                self.assertEqual(kind, files[path]["kind"])
                self.assertTrue(files[path]["blob"])

    def test_change_includes_a_studio_consumer_but_only_new_violations(self):
        report = coverage.inventory(self.head, self.base)
        self.assertIn(STUDIO, report["selected"])
        self.assertIn(SECOND, report["selected"])
        self.assertEqual({SECOND}, {item["path"] for item in report["findings"]})
        self.assertEqual([], coverage.inventory(self.head, self.head)["findings"])
        self.assertEqual(json.dumps(report), json.dumps(coverage.inventory(self.head, self.base)))

    def test_a_missing_root_or_broken_solution_cannot_shrink_a_review(self):
        Path("samples/Example.cs").unlink()
        missing = self.commit({"hosts/Extra.cs": ""})
        with self.assertRaisesRegex(ValueError, "samples"):
            coverage.inventory(missing)
        malformed = self.commit({"samples/Example.cs": "", "Elsa.Server.slnx": "<Solution>"})
        with self.assertRaisesRegex(ValueError, "Elsa.Server.slnx"):
            coverage.inventory(malformed)

    def test_unknown_revisions_and_empty_baselines_are_incomplete(self):
        for revision in ["no-such-commit", "", "--all"]:
            with self.subTest(revision=revision), self.assertRaises(ValueError):
                coverage.inventory(self.head, revision)

    def test_a_real_template_stays_in_the_report_and_a_similarly_named_folder_gets_no_exemption(self):
        path = "modules/Orders/templates/example/"
        project = path + "src/Sample.csproj"
        head = self.commit({project: "<Project/>"})
        self.assertIn(project, {item["path"] for item in coverage.inventory(head)["findings"]})
        template = self.commit({path + ".template.config/template.json": '{"identity":"Example.Template"}'})
        report = coverage.inventory(template)
        self.assertEqual("template", report["projects"][project]["solution"])
        self.assertIn(".template.config/template.json", report["projects"][project]["evidence"])

    def test_invalid_template_identities_do_not_exempt_an_unlisted_test_project(self):
        marker = "engine/tests/New/.template.config/template.json"
        for identity in (True, "  "):
            with self.subTest(identity=identity):
                head = self.commit({marker: json.dumps({"identity": identity})})
                with self.assertRaisesRegex(ValueError, marker):
                    coverage.inventory(head)

    def test_a_project_removed_from_disk_but_left_in_a_solution_is_reported(self):
        Path(CORE).unlink()
        report = coverage.inventory(self.commit({"Elsa.Server.slnx": solution(CORE, ACTORS, ENGINE, SHARED)}))
        self.assertIn(("missing-project", CORE), {(row["rule"], row["path"]) for row in report["findings"]})

    def test_test_helpers_are_not_executable_suites_and_tests_outside_the_usual_roots_still_count(self):
        helper = "tests/Support/Database.csproj"
        suite = "outside/Provider.csproj"
        head = self.commit({helper: "<Project/>", suite: TEST_PROJECT,
                            "Elsa.Server.slnx": solution(CORE, ACTORS, ENGINE, SHARED, helper, suite)})
        issues = coverage.inventory(head, self.head)["findings"]
        self.assertEqual([("missing-tier", suite)], [(item["rule"], item["path"]) for item in issues])

    def test_one_added_violation_and_one_untouched_violation_do_not_collapse(self):
        new = "foundation/Actors/src/Second/Second.csproj"
        Path(SECOND).unlink()
        head = self.commit({new: "<Project/>", "Elsa.Server.slnx": solution(CORE, ACTORS, ENGINE, SHARED)})
        self.assertEqual([new], [item["path"] for item in coverage.inventory(head, self.base)["findings"]])
        self.assertEqual(sorted([FIRST, new]), [item["path"] for item in coverage.inventory(head)["findings"]])

    def test_the_cli_requires_one_mode_and_a_real_head(self):
        for args in [[], ["--full", "--base", self.base, "--head", self.head],
                     ["--base", self.base], ["--head", self.head],
                     ["--base", self.base, "--base", self.head, "--head", self.head],
                     ["--head", self.head, "--head", self.base, "--full"],
                     ["--full", "--full", "--head", self.head],
                     ["--full", "--head", self.head, "--evidence", "a", "--evidence", "b"]]:
            with self.subTest(args=args), self.assertRaises(SystemExit) as result, contextlib.redirect_stderr(io.StringIO()):
                coverage.main(args)
            self.assertEqual(2, result.exception.code)

    def test_unknown_head_has_a_machine_readable_incomplete_outcome(self):
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            self.assertEqual(2, coverage.main(["--full", "--head", "no-such-commit", "--json"]))
        self.assertIn("no-such-commit", json.loads(output.getvalue())["incomplete"][0])

    def test_a_workspace_dependency_keeps_the_affected_studio_package_visible(self):
        client = "modules/Orders/studio/Client"
        for section in ("dependencies", "optionalDependencies"):
            with self.subTest(section=section):
                package = {"name": "orders", section: {"@elsa/ui": "workspace:*"}, "scripts": {"test": "vitest"}}
                head = self.commit({client + "/package.json": json.dumps(package)})
                tip = self.commit({"studio/ui/button.ts": f"export const label = '{section}'"})
                report = coverage.inventory(tip, head)
                self.assertIn(client, report["studio"]["affectedTests"])
                self.assertEqual(["@elsa/ui"], report["studio"]["packages"][client]["uses"])

    def test_partial_workspace_input_cannot_hide_a_tracked_studio_client(self):
        workspace = "studio/pnpm-workspace.yaml"
        client = "modules/Orders/studio/Client"
        for broken in ("[broken", '"../modules/*/studio/Cli'):
            with self.subTest(broken=broken):
                head = self.commit({workspace: f'packages:\n  - "ui"\n  - {broken}\n',
                                    client + "/package.json": '{"name":"orders"}'})
                with self.assertRaisesRegex(ValueError, f"{workspace}.*{client}"):
                    coverage.inventory(head)

    def test_ambiguous_or_unresolved_package_names_are_incomplete(self):
        client = "modules/Orders/studio/Client/package.json"
        for package in ({"name": "@elsa/ui"}, {"dependencies": {"@elsa/missing": "workspace:*"}}):
            with self.subTest(package=package):
                head = self.commit({client: json.dumps(package)})
                with self.assertRaisesRegex(ValueError, "@elsa/"):
                    coverage.inventory(head)

    def test_an_unreadable_workspace_or_package_cannot_hide_a_consumer(self):
        client = "modules/Orders/studio/Client/package.json"
        for name, contents in [(client, value) for value in (
                "{", "[]", '{"name":[]}', '{"scripts":"test"}', '{"dependencies":[1]}',
                '{"peerDependencies":false}', '{"devDependencies":{"@elsa/ui":[]}}'
        )] + [("studio/pnpm-workspace.yaml", "packages: []")]:
            with self.subTest(contents=contents):
                head = self.commit({client: "{}", name: contents})
                output = io.StringIO()
                with contextlib.redirect_stdout(output):
                    self.assertEqual(2, coverage.main(["--full", "--head", head, "--json"]))
                self.assertIn(name, json.loads(output.getvalue())["incomplete"][0])

    def test_a_mode_only_change_to_shared_tooling_still_selects_affected_projects(self):
        script = "tools/ci/run.sh"
        base = self.commit({script: "exit 0"})
        self.git("update-index", "--chmod=+x", script)
        self.git("commit", "--quiet", "-m", "Make the script executable")
        report = coverage.inventory("HEAD", base)
        self.assertIn(CORE, report["selected"])
        self.assertEqual("100755", report["files"][script]["mode"])

    def test_an_unsupported_project_is_incomplete_whether_listed_in_a_solution_or_not(self):
        for suffix, listed in [("fsproj", True), ("vbproj", False)]:
            project = "modules/Orders/src/Extra/Extra." + suffix
            files = {project: "<Project/>"}
            if listed:
                files["Elsa.Server.slnx"] = solution(CORE, ACTORS, ENGINE, SHARED, project)
            with self.subTest(project=project):
                head = self.commit(files)
                with self.assertRaisesRegex(ValueError, project):
                    coverage.inventory(head)
                Path(project).unlink()

    def test_msbuild_namespaces_do_not_hide_test_projects_from_the_tier_check(self):
        for declaration in (TEST_PROJECT, "<Project><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup></Project>"):
            with self.subTest(declaration=declaration):
                xml = declaration.replace("<Project>", '<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">')
                head = self.commit({CORE: xml})
                self.assertIn(("missing-tier", CORE),
                              {(row["rule"], row["path"]) for row in coverage.inventory(head, self.head)["findings"]})

    def test_a_broken_tier_row_is_an_incomplete_review_not_a_traceback(self):
        manifest = "tools/ci/test-tiers.json"
        data = json.loads(Path(manifest).read_text())
        data["projects"].append({"tier": "pr"})
        head = self.commit({manifest: json.dumps(data)})
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            self.assertEqual(2, coverage.main(["--full", "--head", head, "--json"]))
        self.assertIn("tier", json.loads(output.getvalue())["incomplete"][0])

    def test_the_complete_cli_distinguishes_open_and_clean_from_unexamined(self):
        for base, expected in ((self.base, 1), (self.head, 0)):
            receipt = {"base": base, "head": self.head, "mode": "change"}
            layout = receipt | {"findings": []}
            evidence = receipt | {"checks": {name: {"status": "passed", "proof": f"{name}.trx", "examined": 1}
                                             for name in coverage.CHECKS}}
            Path("results.json").write_text(json.dumps(evidence))
            output = io.StringIO()
            args = ["--base", base, "--head", self.head, "--json", "--evidence", "results.json"]
            with self.subTest(base=base), mock.patch.object(coverage, "run_layout", return_value=layout), \
                    contextlib.redirect_stdout(output):
                self.assertEqual(expected, coverage.main(args))
                self.assertEqual(["clean", "open"][expected], json.loads(output.getvalue())["outcome"])


class ProducerTests(unittest.TestCase):
    def setUp(self):
        self.report = {"head": "b" * 40, "mode": "change", "base": "a" * 40,
                       "files": {CORE: {}, ENGINE: {}}, "findings": []}
        self.layout = {key: self.report[key] for key in ("head", "base", "mode")}
        self.layout["findings"] = [{"path": CORE, "rule": "namespace", "owner": CORE,
                                    "subject": "Order", "observed": "Old", "advice": "Use Orders"}]
        self.evidence = {key: self.report[key] for key in ("head", "base", "mode")}
        self.evidence["checks"] = {
            name: {"status": "passed", "proof": f"results/{name}.txt", "examined": 1}
            for name in ("semantic", "core-dependencies", "installed-consumer", "protected-operations", "stored-contracts")
        }

    def test_a_layout_finding_is_preserved_including_the_owner_and_advice(self):
        problems = coverage.producer_results(self.report, self.layout, self.evidence)
        self.assertEqual([], problems)
        self.assertEqual(self.layout["findings"], self.report["findings"])

    def test_layout_cannot_report_success_for_a_different_revision_or_an_unknown_path(self):
        for change in ({"head": self.report["base"]}, {"mode": "full"}, {"base": None}, {"findings": None},
                       {"findings": [self.layout["findings"][0] | {"path": "missing.cs"}]},
                       {"findings": [{"path": CORE, "rule": "namespace"}]}):
            with self.subTest(change=change):
                problems = coverage.producer_results(self.report, self.layout | change, self.evidence)
                self.assertTrue(any("layout" in problem for problem in problems))

    def test_a_clean_layout_does_not_replace_a_missing_semantic_or_execution_result(self):
        for name in self.evidence["checks"]:
            checks = dict(self.evidence["checks"])
            del checks[name]
            with self.subTest(name=name):
                problems = coverage.producer_results(self.report, self.layout | {"findings": []},
                                                     self.evidence | {"checks": checks})
                self.assertTrue(any(name in problem for problem in problems))

    def test_empty_unavailable_or_skipped_suites_are_incomplete(self):
        check = self.evidence["checks"]["protected-operations"]
        for change in ({"status": "skipped"}, {"status": "unavailable"}, {"examined": 0},
                       {"examined": True}, {"proof": "  "}, {"status": "failed"}):
            with self.subTest(change=change):
                evidence = self.evidence | {"checks": self.evidence["checks"] | {"protected-operations": check | change}}
                problems = coverage.producer_results(self.report, self.layout | {"findings": []}, evidence)
                self.assertTrue(any("protected-operations" in problem for problem in problems))
