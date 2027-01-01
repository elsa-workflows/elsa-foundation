import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
from xml.etree import ElementTree

from module_layout import Layout, changes, findings

SAMPLE = "modules/Sample/src/Elsa.Sample/"
OTHER = "modules/Other/src/"
PROJECT = {f"{SAMPLE}Elsa.Sample.csproj": "<Project />"}


def source(path, body="", root="Elsa.Sample", using=""):
    folder = path.rsplit("/", 1)[0].replace("/", ".") if "/" in path else ""
    return {f"{SAMPLE}{path}": f"{using}\nnamespace {root}{'.' + folder if folder else ''};\n{body}"}


def problems(head, base=None, moved=None):
    return [item.advice for item in changes(Layout({**PROJECT, **(base or {})}), Layout({**PROJECT, **head}), moved or {})]


class FolderTests(unittest.TestCase):
    def test_a_capability_may_be_flat_or_group_its_own_operations_and_models(self):
        for folder in ["Management", "Management/Rotate", "Management/Models", "Management/Services"]:
            with self.subTest(folder=folder):
                self.assertEqual([], problems(source(f"{folder}/Rotation.cs", "public record Rotation;")))

    def test_technical_buckets_are_relative_to_the_nearest_project(self):
        project = SAMPLE + "Management/Inner/Elsa.Inner.csproj"
        for root in ("Models", "Contracts", "Services", "Endpoints", "Controllers"):
            with self.subTest(root=root):
                relative = f"Management/Inner/{root}/Order.cs"
                files = {**PROJECT, project: "<Project><RootNamespace>Custom</RootNamespace></Project>",
                         SAMPLE + relative: f"namespace Custom.{root}; public class Order;"}
                item, = findings(Layout(files))
                self.assertEqual(("root-group", project, SAMPLE + relative, "Order", root),
                                 (item.rule, item.owner, item.path, item.subject, item.observed))
                self.assertIn("capability", item.advice)

    def test_backend_tests_follow_their_own_capability_without_an_endpoint(self):
        folder = "modules/Sample/tests/Tests/"
        files = {folder + "Sample.Tests.csproj": "<Project />",
                 folder + "Management/Models/OrderTests.cs": "namespace Sample.Tests.Management.Models;",
                 folder + "Models/OtherTests.cs": "namespace Sample.Tests.Models;"}
        item, = findings(Layout(files))
        self.assertEqual(folder + "Models/OtherTests.cs", item.path)

    def test_shared_execution_concerns_remain_valid_and_graph_root_groups_are_findings(self):
        for project, group, invalid in [
            ("engine/src/Elsa.Workflows.Engine", "Turns", False),
            ("foundation/Actors/src/Actors", "Ownership", False),
            ("engine/src/Runtime/Graph", "Continuations", False),
            ("engine/src/Runtime/Graph", "Models", True),
            ("engine/src/Runtime/Graph", "Contracts", True),
        ]:
            with self.subTest(group=group):
                files = {f"{project}/Example.csproj": "<Project />",
                         f"{project}/{group}/Wait.cs": f"namespace Example.{group}; record Wait;"}
                current = Layout(files)
                self.assertEqual(["root-group"] if invalid else [], [item.rule for item in findings(current)])
                self.assertEqual(findings(current), changes(Layout({}), current, {}))
                self.assertEqual([], changes(current, current, {}))

    def test_ambiguous_or_missing_ownership_requires_review(self):
        item = source("Item.cs", "record Item;")
        for projects in ({}, {**PROJECT, SAMPLE + "Other.csproj": "<Project />"}):
            with self.subTest(projects=projects):
                problem, = findings(Layout({**item, **projects}))
                self.assertEqual(("ownership", None), (problem.rule, problem.owner))

    def test_the_change_that_moves_a_module_is_checked(self):
        self.assertEqual(1, len(problems(source("Orders/Order.cs", root="Wrong"), base=source("Models/Order.cs"))))


class ChangeTests(unittest.TestCase):
    legacy = {**PROJECT, **source("Models/Order.cs", "public record Order;")}

    def test_old_debt_cannot_hide_a_new_file_or_declaration_in_the_same_group(self):
        for addition in (source("Models/Item.cs", "class Item;"),
                         source("Models/Order.cs", "record Order; record struct Item;")):
            with self.subTest(addition=addition):
                current = Layout({**self.legacy, **addition})
                item, = changes(Layout(self.legacy), current, {})
                self.assertEqual(("root-group", "Item"), (item.rule, item.subject))
                self.assertEqual(2, len(findings(current)))

    def test_a_different_offending_namespace_or_group_is_new(self):
        old = source("Models/Order.cs", "record Order;", root="Bad")
        new = source("Models/Order.cs", "record Order;", root="Worse")
        self.assertEqual(["The namespace is Worse.Models, but the folder says Elsa.Sample.Models."], problems(new, old))
        moved = {SAMPLE + "Contracts/Order.cs": SAMPLE + "Models/Order.cs"}
        self.assertEqual(1, len(problems(source("Contracts/Order.cs", "record Order;"), self.legacy, moved)))
        self.assertEqual([], problems({}, self.legacy))

    def test_a_project_move_carries_only_the_old_finding(self):
        original = SAMPLE + "Models/Order.cs"
        destination = OTHER + "Models/Order.cs"
        project = OTHER + "Other.csproj"
        new = Layout({project: "<Project />", destination: self.legacy[original]})
        item, = changes(Layout(self.legacy), new, {destination: original})
        self.assertEqual(("namespace", destination, project), (item.rule, item.path, item.owner))
        self.assertEqual([("namespace", project), ("root-group", project)],
                         [(item.rule, item.owner) for item in findings(new)])

    def test_splitting_a_file_tracks_a_unique_declaration_and_never_waives_a_copy(self):
        original = SAMPLE + "Models/Order.cs"
        base = Layout({**PROJECT, **source("Models/Order.cs", "record Order; record Item;")})
        head = Layout({**self.legacy, **source("Models/Item.cs", "record Item;")})
        self.assertEqual([], changes(base, head, {}))
        duplicate = SAMPLE + "Models/Copy.cs"
        copy = Layout({**self.legacy, duplicate: self.legacy[original]})
        item, = changes(Layout(self.legacy), copy, {duplicate: original})
        self.assertEqual(duplicate, item.path)
        self.assertEqual([], changes(head, Layout(self.legacy), {}))

    def test_correcting_an_original_in_place_cannot_exempt_a_copy_of_its_old_contents(self):
        old = source("Management/Order.cs", "record Order;", root="Wrong")
        corrected = source("Management/Order.cs", "record Order;")
        head = {**corrected, SAMPLE + "Management/Copy.cs": next(iter(old.values()))}
        self.assertEqual(["The namespace is Wrong.Management, but the folder says Elsa.Sample.Management."],
                         problems(head, old))

    def test_a_declaration_can_split_into_the_same_group_under_a_new_project_root(self):
        base = Layout({**PROJECT, **source("Models/Order.cs", "record Order; record Item;")})
        head = Layout({**self.legacy, OTHER + "New.csproj": "<Project />",
                       OTHER + "Models/Item.cs": "namespace New.Models; record Item;"})
        self.assertEqual([], changes(base, head, {}))
        self.assertEqual(2, len(findings(head)))

    def test_each_block_namespace_applies_only_to_its_own_declarations(self):
        text = """
namespace Elsa.Sample { namespace Orders { public record Order; } }
namespace Wrong { public record Invoice; }
public class Outside;
"""
        items = findings(Layout({**PROJECT, SAMPLE + "Orders/Order.cs": text}))
        self.assertEqual(["Invoice", "Outside"], [item.subject for item in items])
        self.assertEqual(["Wrong -> Elsa.Sample.Orders", "<global> -> Elsa.Sample.Orders"],
                         [item.observed for item in items])

    def test_generic_arity_and_delegates_identify_distinct_declarations(self):
        path = "Models/Order.cs"
        previous = source(path, "record Order<T>;")
        for declaration in ("record Order;", "record Order<T, U>;", "delegate void Shipped();",
                            "delegate ValueTask<T> Load<T>(T value);"):
            with self.subTest(declaration=declaration):
                self.assertEqual(1, len(problems(source(path, declaration), previous)))
        self.assertEqual(1, len(problems({SAMPLE + "Rotate.cs": "public delegate void Rotate();"})))

    def test_a_surviving_declaration_at_its_git_destination_keeps_its_history(self):
        before = SAMPLE + "Models/Order.cs"
        after = SAMPLE + "Management/Order.cs"
        copy = OTHER + "Models/Order.cs"
        files = {**PROJECT, **source("Management/Order.cs", "record Order;"),
                 OTHER + "New.csproj": "<Project />", copy: "namespace New.Models; record Order;"}
        item, = changes(Layout(self.legacy), Layout(files), {after: before})
        self.assertEqual(copy, item.path)

    def test_splitting_a_file_with_the_old_namespace_reports_just_the_mismatch(self):
        before = Layout({**PROJECT, **source("Models/Order.cs", "record Order; record Item;")})
        files = {**self.legacy, OTHER + "New.csproj": "<Project />",
                 OTHER + "Models/Item.cs": "namespace Elsa.Sample.Models; record Item;"}
        item, = changes(before, Layout(files), {})
        self.assertEqual(("namespace", "Item"), (item.rule, item.subject))

    def test_a_nested_type_and_its_enclosing_type_identify_one_subject(self):
        old = source("Models/Orders.cs", "class First<T> { record State; } class Second;")
        new = source("Models/Orders.cs", "class First<T> {} class Second { record State; }")
        item, = changes(Layout({**PROJECT, **old}), Layout({**PROJECT, **new}), {})
        self.assertEqual("Second.State", item.subject)

    def test_real_template_and_migration_capabilities_are_reviewed(self):
        for root, path in (("modules/Workflows/src/Design/Api", "Endpoints/Templates/Create/Endpoint.cs"),
                           ("foundation/Persistence/tests/EntityFrameworkCore/Migrations/Tests", "Example.cs")):
            with self.subTest(root=root):
                files = {root + "/Sample.csproj": "<Project />", root + "/" + path: "namespace Wrong; record Example;"}
                self.assertIn("namespace", [item.rule for item in findings(Layout(files))])
        ignored = ["modules/Integrations/templates/example/src/Example.cs", SAMPLE + "Migrations/20261227092136_Initial.cs",
                   SAMPLE + "Migrations/WorkflowModelSnapshot.cs"]
        self.assertEqual([], problems({path: "namespace Wrong;" for path in ignored}))

    def test_ambiguous_partial_declarations_do_not_transfer_history_without_a_move(self):
        first = source("Models/First.cs", "partial class Order;")
        second = source("Models/Second.cs", "partial class Order;")
        new = source("Models/Combined.cs", "class Order;")
        self.assertEqual(1, len(problems(new, {**first, **second})))

    def test_comments_literals_expressions_and_constraints_are_not_declarations(self):
        body = '''
// record Comment;
[Example("class String;")]
public sealed class Container<T, U>
    where T : class
    where U : class
{
    void Visit() {
        foreach (var record in items)
            if (record is not null) Save(record with { Count = 2 });
    }
}
'''
        current = Layout({**PROJECT, **source("Models/Container.cs", body)})
        self.assertEqual(["Container<,>"], [item.subject for item in findings(current)])

    def test_removing_the_namespace_from_a_type_is_a_finding(self):
        self.assertEqual([], problems({SAMPLE + "GlobalUsings.cs": "global using System;"}))
        self.assertEqual(1, len(problems({SAMPLE + "Item.cs": "record Item;"})))


class LinkedTests(unittest.TestCase):
    shared = "engine/tests/Model/Migration/InMemoryActorFixture.cs"
    checks = "engine/tests/Model/Migration/Checks/Checks.csproj"
    sqlite = "engine/tests/Model/Migration/SqliteFixture/Sqlite.csproj"
    fixture = {shared: "namespace Elsa.Model.Migration; internal class InMemoryActorFixture;"}
    helper = "engine/tests/Model/Migration/Helper.cs"
    include = '<Compile Include="../InMemoryActorFixture.cs" Link="InMemoryActorFixture.cs" />'

    @staticmethod
    def project(content):
        return f'<Project><ItemGroup>{content}</ItemGroup></Project>'

    def test_explicit_links_identify_each_test_project_without_inventing_a_shared_root_namespace(self):
        for projects in ({self.checks: self.project(self.include)},
                         {self.checks: self.project(self.include),
                          self.sqlite: self.project(self.include.replace("../", "..\\"))}):
            with self.subTest(projects=projects):
                layout = Layout(self.fixture | projects)
                self.assertEqual(sorted(projects), layout.linked_owners[self.shared])
                self.assertEqual([], findings(layout))
                problem, = changes(layout, Layout(self.fixture), {})
                self.assertEqual(("ownership", self.shared), (problem.rule, problem.path))

    def test_a_literal_include_list_places_each_source_under_its_link_base(self):
        item = r'<Compile Include="..\InMemoryActorFixture.cs; ..\Helper.cs;" LinkBase="Shared" />'
        layout = Layout(self.fixture | {self.helper: "class Helper {}", self.checks: self.project(item)})
        self.assertEqual([(self.checks, "Shared/InMemoryActorFixture.cs")], layout.linked[self.shared])
        self.assertEqual([(self.checks, "Shared/Helper.cs")], layout.linked[self.helper])

    def test_a_link_base_cannot_place_two_files_at_the_same_logical_path(self):
        other = "engine/tests/Model/Migration/Other/Helper.cs"
        sources = {self.helper: "class Helper {}", other: "class OtherHelper {}"}
        for items in ('<Compile Include="../Helper.cs;../Other/Helper.cs" LinkBase="Shared" />',
                      '<Compile Include="../Helper.cs" LinkBase="Shared" />'
                      '<Compile Include="../Other/Helper.cs" LinkBase="Shared" />'):
            with self.subTest(items=items):
                ambiguous = Layout(sources | {self.checks: self.project(items)})
                self.assertEqual({}, ambiguous.linked_owners)

                remaining = self.project(items + '<Compile Remove=" ../Other/Helper.cs " />')
                layout = Layout(sources | {self.checks: remaining})
                self.assertEqual({self.helper: [self.checks]}, layout.linked_owners)

    def test_a_conditional_or_unproven_link_does_not_establish_ownership(self):
        for item in (self.include.replace("Compile ", "None "),
                     '<Compile Include="../InMemoryActorFixture.cs;$(MoreFiles)" />',
                     '<Compile Include="../InMemoryActorFixture.cs;../Helper.cs" Link="Same.cs" />',
                     self.include.replace("Include=", 'Condition="false" Include='),
                     self.include.replace('Link="', 'Link="../'),
                     self.include + '<Compile Remove="**/*.cs" />',
                     self.include.replace("Include=", 'Exclude="../InMemoryActorFixture.cs" Include='),
                     self.include.replace("InMemoryActorFixture.cs", "*.cs"),
                     self.include.replace("../", "$(Unknown)/"),
                     self.include + '<Compile Remove="../InMemoryActorFixture.cs" />'):
            with self.subTest(item=item):
                problem, = findings(Layout(self.fixture | {self.checks: self.project(item)}))
                self.assertEqual("ownership", problem.rule)

    def test_conditional_or_conflicting_link_metadata_cannot_establish_ownership(self):
        for metadata in ('<Link Condition="false">Other.cs</Link>',
                         '<Link>First.cs</Link><Link>Second.cs</Link>'):
            item = f'<Compile Include="../InMemoryActorFixture.cs">{metadata}</Compile>'
            with self.subTest(metadata=metadata):
                problem, = findings(Layout(self.fixture | {self.checks: self.project(item)}))
                self.assertEqual("ownership", problem.rule)

    def test_a_nested_removal_needs_evaluation_even_when_the_include_is_literal(self):
        project = (f"<Project><ItemGroup>{self.include}</ItemGroup>"
                   '<Choose><When Condition="true"><ItemGroup><Compile Remove="../InMemoryActorFixture.cs" />'
                   '</ItemGroup></When></Choose></Project>')
        problem, = findings(Layout(self.fixture | {self.checks: project}))
        self.assertEqual("ownership", problem.rule)

    def test_a_link_does_not_replace_physical_ownership_or_resolve_competing_enclosing_projects(self):
        linked = self.fixture | {self.checks: self.project(self.include)}
        parent = "engine/tests/Model/Migration/"
        enclosing = linked | {parent + "First.csproj": "<Project />"}
        problem, = findings(Layout(enclosing))
        self.assertEqual(("namespace", parent + "First.csproj"), (problem.rule, problem.owner))
        problem, = findings(Layout(enclosing | {parent + "Second.csproj": "<Project />"}))
        self.assertEqual("ownership", problem.rule)

    def test_a_virtual_project_wide_folder_is_reported_against_the_project_that_adds_it(self):
        misplaced = self.include.replace('Link="', 'Link="Models/')
        layout = Layout(self.fixture | {self.checks: self.project(self.include), self.sqlite: self.project(misplaced)})
        problem, = findings(layout)
        self.assertEqual(("root-group", self.sqlite, "Models", "InMemoryActorFixture"),
                         (problem.rule, problem.owner, problem.observed, problem.subject))

    def test_link_base_places_the_file_unless_an_explicit_link_takes_precedence(self):
        for metadata, rules in (
            ('LinkBase="Models"', ["root-group"]),
            (r'LinkBase="Models\Common"', ["root-group"]),
            ('LinkBase="$(Folder)"', ["ownership"]),
            ('LinkBase="Models" Link="Support/Fixture.cs"', []),
        ):
            with self.subTest(metadata=metadata):
                item = f'<Compile Include="../InMemoryActorFixture.cs" {metadata} />'
                layout = Layout(self.fixture | {self.checks: self.project(item)})
                self.assertEqual(rules, [item.rule for item in findings(layout)])

    def test_a_new_logical_group_cannot_spend_another_consumers_previous_finding(self):
        flat = self.project(self.include)
        grouped = self.project(self.include.replace('Link="', 'Link="Models/'))
        before = Layout(self.fixture | {self.checks: flat, self.sqlite: grouped})
        for other in (flat, grouped):
            with self.subTest(other=other):
                after = Layout(self.fixture | {self.checks: grouped, self.sqlite: other})
                problem, = changes(before, after, {})
                self.assertEqual(("root-group", self.checks), (problem.rule, problem.owner))

    def test_a_test_project_cannot_adopt_unowned_production_code(self):
        project = "engine/tests/Checks.csproj"
        files = {project: self.project('<Compile Include="../src/Orphan.cs" />'),
                 "engine/src/Orphan.cs": "namespace Test; public class Orphan;"}
        problem, = findings(Layout(files))
        self.assertEqual("ownership", problem.rule)


def protected_run(head, project=next(iter(PROJECT)), contract="Elsa.Sample.Orders.IOrders", *, operation="SaveAsync"):
    cases = []
    for registration in ("default", "replacement"):
        for outcome in ("granted", "denied"):
            cases.append(dict(head=head, scope="production", project=project, contract=contract,
                              operation=operation, registration=registration, outcome=outcome,
                              authorizations=1, invocations=int(outcome == "granted"), mutations=int(outcome == "granted")))
    return cases


def write_results(path, cases, *, outcome="Passed"):
    run = ElementTree.Element("TestRun", xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010")
    results = ElementTree.SubElement(run, "Results")
    for index, case in enumerate(cases):
        test = ElementTree.SubElement(results, "UnitTestResult", outcome=outcome, testName=f"Case{index}",
                                      executionId=f"run-{index}")
        output = ElementTree.SubElement(test, "Output")
        ElementTree.SubElement(output, "StdOut").text = "Elsa.ProtectedOperation " + json.dumps(case)
    summary = ElementTree.SubElement(run, "ResultSummary", outcome="Completed")
    ElementTree.SubElement(summary, "Counters", total=str(len(cases)), passed=str(len(cases)))
    ElementTree.ElementTree(run).write(path)
    return str(path)


class CommandTests(unittest.TestCase):
    def setUp(self):
        repo = TemporaryDirectory()
        self.addCleanup(repo.cleanup)
        self.repo = Path(repo.name)
        self.git("init", "--quiet")

    def git(self, *args):
        return subprocess.check_output(["git", *args], cwd=self.repo, text=True).strip()

    def commit(self, files):
        for name, contents in files.items():
            path = self.repo / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(contents if isinstance(contents, bytes) else contents.encode())
        self.git("add", ".", ":!*.trx")
        self.git("-c", "user.name=Layout", "-c", "user.email=layout@example.invalid",
                 "commit", "--quiet", "-m", "Fixture")
        return self.git("rev-parse", "HEAD")

    def check_layout(self, expected, *args):
        script = Path(__file__).resolve().with_name("module_layout.py")
        result = subprocess.run([sys.executable, script, *args], cwd=self.repo, capture_output=True, text=True)
        self.assertEqual(expected, result.returncode, result.stderr or result.stdout)
        return result

    def write_results(self, cases, *, outcome="Passed"):
        return write_results(self.repo / "results.trx", cases, outcome=outcome)

    def test_only_the_proven_application_contract_passes_in_both_modes(self):
        base = self.commit(PROJECT)
        head = self.commit(source("Orders/IOrders.cs", "public partial interface IOrders { Task SaveAsync(); } "
                                                      "public interface IOther;"))
        results = self.write_results(protected_run(head))
        for mode in (["--full"], ["--base", base]):
            with self.subTest(mode=mode):
                original = self.check_layout(1, *mode, "--json")
                self.assertEqual(["IOrders", "IOther"], [item["subject"] for item in json.loads(original.stdout)["findings"]])
                actual = self.check_layout(1, *mode, "--protected-results", results, "--json")
                report = json.loads(actual.stdout)
                self.assertEqual(["IOther"], [item["subject"] for item in report["findings"]])
                self.assertEqual(["Elsa.Sample.Orders.IOrders"], [item["contract"] for item in report["protected"]])

    def test_simulations_stale_or_unrelated_results_cannot_justify_a_production_interface(self):
        head = self.commit(PROJECT | source("Orders/IOrders.cs", "public partial interface IOrders { Task SaveAsync(); }"))
        for change in ({"scope": "fixture"}, {"head": head[:10]}, {"project": "other.csproj"},
                       {"contract": "Wrong.IOrders"}, {"operation": ""}, {"invocations": True},
                       {"authorizations": 2}, {"invocations": 1}, {"outcome": "granted"}, {"mutations": 1}):
            with self.subTest(change=change):
                cases = protected_run(head)
                cases[-1].update(change)
                failure = self.check_layout(2, "--full", "--protected-results", self.write_results(cases))
                self.assertIn("Layout check incomplete", failure.stderr)

    def test_a_passing_run_cannot_be_applied_to_an_unrelated_operation_or_reused_after_a_move(self):
        order = source("Orders/IOrders.cs", "public partial interface IOrders { Task DeleteAsync(); } "
                                           "public class Other { public void SaveAsync() {} }")
        base = self.commit(PROJECT | order)
        head = self.commit({SAMPLE + "Orders/New.cs": "namespace Elsa.Sample.Orders; class Added;"})
        for revision, change in [(head, {}), (head, {"contract": "Elsa.Sample.Orders.IOther"}),
                                 (head, {"project": "Other.csproj"}), (base, {"operation": "DeleteAsync"})]:
            with self.subTest(revision=revision, change=change):
                cases = [case | change for case in protected_run(revision)]
                self.check_layout(2, "--full", "--head", head, "--protected-results", self.write_results(cases))

    def test_contract_permission_partial_and_project_changes_require_a_new_run(self):
        contract = (Path(__file__).resolve().parents[2] /
                    "tests/Architecture/Fixtures/EmbeddedOperations/Rotation/Contract.cs").read_text()
        project, path = SAMPLE + "Rotation.csproj", SAMPLE + "Contract.cs"
        base = self.commit({project: "<Project />", path: contract})
        results = self.write_results(protected_run(base, project, "Rotation.ISecretAdministration", operation="RotateAsync"))
        self.check_layout(1, "--full")
        self.check_layout(0, "--full", "--protected-results", results)

        for change in (
            {path: contract.replace("secrets.rotate", "other.permission")},
            {path: contract.replace('[RequirePermission("secrets.rotate")]', '')},
            {path: contract + "\npublic partial interface IAnotherOperation;"},
            {SAMPLE + "Second.cs": "namespace Rotation; public partial interface ISecretAdministration;"},
            {SAMPLE + "Escaped.cs": "namespace Rotation; public partial interface @ISecretAdministration { void Delete(); }"},
            {SAMPLE + "Second.g.cs": "namespace Rotation; public partial interface ISecretAdministration { void Delete(); }"},
            {project: '<Project><ItemGroup><Compile Include="../Extra.cs" /></ItemGroup></Project>'},
        ):
            with self.subTest(path=next(iter(change))):
                self.git("switch", "--quiet", "--detach", base)
                self.commit(change)
                error = self.check_layout(2, "--full", "--protected-results", results)
                self.assertIn("reviewed revision", error.stderr)

    def test_changing_one_part_of_a_protected_contract_reopens_the_finding(self):
        first = source("Orders/IOrders.cs", "public partial interface IOrders { Task SaveAsync(); }")
        second = source("Orders/Read.cs", "public partial interface IOrders { Task ReadAsync(); }")
        base = self.commit(PROJECT | first | second)
        results = self.write_results(protected_run(base))
        self.check_layout(0, "--full", "--protected-results", results)

        changed = source("Orders/Read.cs", "public partial interface IOrders { Task DeleteAsync(); }")
        for parts in (first, second, first | changed):
            with self.subTest(parts=parts):
                self.git("switch", "--quiet", "--detach", base)
                for path in (first | second).keys() - parts.keys():
                    self.git("rm", path)
                self.commit(parts)
                delta = self.check_layout(1, "--base", base, "--base-protected-results", results, "--json")
                findings = json.loads(delta.stdout)["findings"]
                self.assertEqual(sorted(parts), sorted(item["path"] for item in findings if item["rule"] == "interface"))
                self.assertEqual(sorted(first.keys() & parts.keys()),
                                 [item["path"] for item in findings if item["rule"] == "protection"])

    def test_evidence_does_not_follow_the_same_contract_into_a_different_project(self):
        contract = source("Orders/IOrders.cs", "public partial interface IOrders { Task SaveAsync(); }")
        base = self.commit(PROJECT | contract)
        project = SAMPLE + "Orders/Elsa.Sample.Orders.csproj"
        head = self.commit({project: "<Project />"})
        before = self.write_results(protected_run(base))
        delta = self.check_layout(1, "--base", base, "--base-protected-results", before, "--json")
        item, = json.loads(delta.stdout)["findings"]
        self.assertEqual(("interface", project, "IOrders"), (item["rule"], item["owner"], item["subject"]))
        self.check_layout(2, "--full", "--protected-results", self.write_results(protected_run(head)))
        self.check_layout(0, "--full", "--protected-results", self.write_results(protected_run(head, project)))

    def test_a_proven_boundary_is_new_debt_when_the_proof_is_lost(self):
        base = self.commit(PROJECT | source("Orders/IOrders.cs", "public partial interface IOrders { Task SaveAsync(); }"))
        head = self.commit(source("Orders/IOrders.cs", "public partial interface IOrders { Task DeleteAsync(); }"))
        results = self.write_results(protected_run(base))
        delta = self.check_layout(1, "--base", base, "--head", head, "--base-protected-results", results, "--json")
        self.assertEqual(["IOrders"], [item["subject"] for item in json.loads(delta.stdout)["findings"]])
        self.check_layout(2, "--full", "--base-protected-results", results)

    def test_a_nested_interface_is_resolved_by_its_project_and_fully_qualified_name(self):
        body = "public partial interface IOrders { Task SaveAsync(); }"
        nested = source("Orders/Service.cs", "public partial class Service { " + body + " }")
        name = "Elsa.Sample.Orders.Service.IOrders"
        project = next(iter(PROJECT))
        head = self.commit(PROJECT | nested)
        self.check_layout(0, "--full", "--protected-results", self.write_results(protected_run(head, project, name)))
        # A namespace with the same spelling cannot establish which type was tested.
        ambiguous = self.commit(source("Orders/Service/IOrders.cs", body))
        self.check_layout(2, "--full", "--protected-results", self.write_results(protected_run(ambiguous, project, name)))

    def test_proof_for_one_operation_cannot_hide_a_lost_proof_on_the_same_interface(self):
        first = source("Orders/Save.cs", "public partial interface IOrders { Task SaveAsync(); }")
        second = source("Orders/Delete.cs", "partial interface IOrders { Task DeleteAsync(); }")
        base = self.commit(PROJECT | first | second)
        before = protected_run(base)
        before += protected_run(base, operation="DeleteAsync")
        previous = write_results(self.repo / "base.trx", before)
        head = self.commit(source("Orders/Other.cs", "class Other {}"))
        args = ["--base", base, "--base-protected-results", previous, "--protected-results"]
        report = self.check_layout(1, *args, self.write_results(protected_run(head)), "--json")
        item, = json.loads(report.stdout)["findings"]
        self.assertEqual(("protection", "Elsa.Sample.Orders.IOrders.DeleteAsync", next(iter(second))),
                         (item["rule"], item["subject"], item["path"]))
        self.check_layout(0, *args, self.write_results([case | {"head": head} for case in before]))
        retired = self.commit(source("Orders/Delete.cs", "partial interface IOrders {}"))
        self.check_layout(0, *args, self.write_results(protected_run(retired)))

    def test_removing_partial_or_documenting_the_extension_does_not_retire_a_protected_operation(self):
        body = "public partial interface IOrders { Task SaveAsync(); }"
        base = self.commit(PROJECT | source("Orders/IOrders.cs", body))
        before = self.write_results(protected_run(base))
        head = self.commit(source("Orders/IOrders.cs", body.replace("partial ", ""))
                           | {SAMPLE + "EXTENSION_POINTS.md": "IOrders"}
                           | source("Zulu/Other.cs", "public interface IOther;"))
        delta = self.check_layout(1, "--base", base, "--base-protected-results", before, "--json")
        self.assertEqual(["protection", "interface"], [item["rule"] for item in json.loads(delta.stdout)["findings"]])
        self.check_layout(2, "--full", "--protected-results", self.write_results(protected_run(head)))

    def test_implicit_internal_access_keeps_the_same_operation_in_scope(self):
        body = "internal partial interface IOrders { Task SaveAsync(); }"
        base = self.commit(PROJECT | source("Orders/IOrders.cs", body))
        before = self.write_results(protected_run(base))
        for prefix, expected in (("internal ", 0), ("internal partial ", 2)):
            head = self.commit(source("Orders/IOrders.cs", body.removeprefix(prefix)))
            delta = self.check_layout(1, "--base", base, "--base-protected-results", before, "--json")
            self.assertEqual(["protection"], [item["rule"] for item in json.loads(delta.stdout)["findings"]])
            after = write_results(self.repo / "head.trx", protected_run(head))
            self.check_layout(expected, "--full", "--protected-results", after)

    def test_file_local_and_private_nested_interfaces_cannot_accept_public_proof(self):
        body = "partial interface IOrders { Task SaveAsync(); }"
        for declaration, name in (("file " + body, "IOrders"), ("class Service { " + body + " }", "Service.IOrders")):
            head = self.commit(PROJECT | source("Orders/IOrders.cs", declaration))
            cases = protected_run(head, contract="Elsa.Sample.Orders." + name)
            self.check_layout(2, "--full", "--protected-results", self.write_results(cases))

    def test_a_file_local_lookalike_cannot_supply_another_interfaces_method(self):
        body = "public partial interface IOrders { Task DeleteAsync(); }"
        for ordinary, local, name in (
            (body, "file partial interface IOrders { Task SaveAsync(); }", "IOrders"),
            ("public class Service { " + body + " }",
             "file class Service { public partial interface IOrders { Task SaveAsync(); } }", "Service.IOrders"),
        ):
            head = self.commit(PROJECT | source("Orders/IOrders.cs", ordinary) | source("Orders/Local.cs", local))
            cases = protected_run(head, contract="Elsa.Sample.Orders." + name)
            self.check_layout(2, "--full", "--protected-results", self.write_results(cases))

    def test_a_call_or_nested_member_cannot_stand_in_for_a_direct_operation(self):
        for body in ("Task DeleteAsync() => Other.SaveAsync();", "interface IOther { Task SaveAsync(); }",
                     "Task DeleteAsync() { return SaveAsync(); }", "Task DeleteAsync(string s = nameof(SaveAsync()));",
                     "public record SaveAsync(int Id);", "public class SaveAsync(int id) {}"):
            with self.subTest(body=body):
                head = self.commit(PROJECT | source("Orders/IOrders.cs", "public partial interface IOrders { " + body + " }"))
                self.check_layout(2, "--full", "--protected-results", self.write_results(protected_run(head)))

    def test_a_generic_operation_can_be_declared_in_a_second_part_without_access_modifiers(self):
        for signature in ("Task SaveAsync<T>(T value);", "Task<(int Count, string Name)> SaveAsync();"):
            with self.subTest(signature=signature):
                head = self.commit(PROJECT | source("Orders/IOrders.cs", "public partial interface IOrders {}")
                                   | source("Orders/Save.cs", "partial interface IOrders { " + signature + " }"))
                self.check_layout(0, "--full", "--protected-results", self.write_results(protected_run(head)))

    def test_the_host_must_complete_even_when_all_recorded_operations_pass(self):
        head = self.commit(PROJECT | source("Orders/IOrders.cs", "public partial interface IOrders { Task SaveAsync(); }"))
        path = self.write_results(protected_run(head))
        log = ElementTree.parse(path)
        summary = log.find("{*}ResultSummary")
        namespace = summary.tag.split("}")[0] + "}"
        ElementTree.SubElement(summary, namespace + "RunInfo", outcome="Error").text = "Test host crashed"
        log.write(path)
        self.check_layout(2, "--full", "--protected-results", path)

    def test_mixed_missing_and_skipped_authorization_cases_are_incomplete(self):
        head = self.commit(PROJECT | source("Orders/IOrders.cs", "public partial interface IOrders { Task SaveAsync(); }"))
        cases = protected_run(head)
        invalid = [[], cases[:-1], cases + cases[:1], cases[:-1] + [cases[-1] | {"operation": "DeleteAsync"}]]
        for run in invalid:
            with self.subTest(run=run):
                self.check_layout(2, "--full", "--protected-results", self.write_results(run))
        for outcome in ("Failed", "NotExecuted"):
            self.check_layout(2, "--full", "--protected-results", self.write_results(cases, outcome=outcome))
        self.check_layout(2, "--full", "--protected-results", "absent.trx")

    def test_a_project_with_only_linked_sources_owns_the_file_in_that_revision(self):
        base = self.commit(LinkedTests.fixture | {LinkedTests.checks: LinkedTests.project(LinkedTests.include)})
        self.commit({LinkedTests.checks: "<Project />"})
        full = json.loads(self.check_layout(0, "--full", "--head", base, "--json").stdout)
        self.assertEqual({LinkedTests.shared: [LinkedTests.checks]}, full["linkedOwners"])
        delta = json.loads(self.check_layout(1, "--base", base, "--json").stdout)
        self.assertEqual({}, delta["linkedOwners"])
        item, = delta["findings"]
        self.assertEqual(("ownership", LinkedTests.shared), (item["rule"], item["path"]))

    def test_inventory_and_change_reports_use_the_same_sorted_facts(self):
        base = self.commit(ChangeTests.legacy)
        path = SAMPLE + "Management/Item.cs"
        head = self.commit({path: "namespace Wrong; record Item;"})
        full = self.check_layout(1, "--full", "--json").stdout
        self.assertEqual(full, self.check_layout(1, "--head", head, "--full", "--json").stdout)
        inventory = json.loads(full)
        self.assertEqual(("full", head, None), (inventory["mode"], inventory["head"], inventory["base"]))
        self.assertEqual(["namespace", "root-group"], [item["rule"] for item in inventory["findings"]])
        delta = json.loads(self.check_layout(1, "--base", base, "--json").stdout)
        self.assertEqual(("change", head, base), (delta["mode"], delta["head"], delta["base"]))
        self.assertEqual(inventory["findings"][:1], delta["findings"])
        self.assertIn(f"::error file={path}::[namespace]", self.check_layout(1, "--base", base).stdout)
        self.assertEqual("", self.check_layout(0, "--base", base, "--head", base).stdout)

    def test_git_rename_keeps_the_old_finding_but_reports_the_new_namespace_error(self):
        before = self.commit(ChangeTests.legacy)
        previous = SAMPLE + "Models/Order.cs"
        destination = OTHER + "Models/Order.cs"
        (self.repo / previous).unlink()
        self.commit({OTHER + "Other.csproj": "<Project />", destination: ChangeTests.legacy[previous]})
        item, = json.loads(self.check_layout(1, "--base", before, "--json").stdout)["findings"]
        self.assertEqual((destination, "namespace"), (item["path"], item["rule"]))

    def test_incomplete_input_is_distinct_from_a_completed_inventory_with_findings(self):
        path = SAMPLE + "Item.cs"
        self.commit({**PROJECT, path: b"\xff"})
        self.assertIn(path, self.check_layout(2, "--full").stderr)
        self.commit({path: '// \ufffd', SAMPLE + "Elsa.Sample.csproj": "<Project>"})
        self.assertIn("Elsa.Sample.csproj", self.check_layout(2, "--full").stderr)
        self.commit(PROJECT)
        self.check_layout(0, "--full")
        self.check_layout(2, "--base", "missing-ref")


class NamespaceTests(unittest.TestCase):
    def test_a_namespace_that_differs_from_the_folder_fails(self):
        self.assertEqual(["The namespace is Wrong.Orders, but the folder says Elsa.Sample.Orders."],
                         problems(source("Orders/Order.cs", root="Wrong")))

    def test_an_existing_difference_passes_until_the_file_moves(self):
        old = source("Order.cs", root="Wrong")
        self.assertEqual([], problems(old, base=old))
        new = source("Orders/Order.cs", root="Wrong")
        self.assertEqual(1, len(problems(new, base=old, moved={f"{SAMPLE}Orders/Order.cs": f"{SAMPLE}Order.cs"})))

    def test_an_existing_difference_passes_when_the_whole_project_moves(self):
        old = {**PROJECT, **source("Order.cs", root="Wrong")}
        new = {path.replace("/Sample/", "/Renamed/"): text for path, text in old.items()}
        self.assertEqual([], problems(new, base=old, moved=dict(zip(new, old))))

    def test_a_declared_root_namespace_counts(self):
        head = {f"{SAMPLE}Elsa.Sample.csproj": "<RootNamespace>Custom</RootNamespace>", **source("Orders/Order.cs", root="Custom")}
        self.assertEqual([], problems(head))


class SliceTests(unittest.TestCase):
    slices = {**source("Orders/Ship/ShipOrderEndpoint.cs"), **source("Orders/Bill/BillOrderEndpoint.cs")}

    def test_a_slice_that_uses_another_slice_fails(self):
        head = {**self.slices, **source("Orders/Ship/ShipOrder.cs", using="using Elsa.Sample.Orders.Bill;")}
        self.assertEqual([f"This slice uses the slice {SAMPLE}Orders/Bill. Move what both need to {SAMPLE}Orders."], problems(head))
        self.assertEqual([], problems(head, base=head))

    def test_renaming_a_file_preserves_an_unchanged_import(self):
        before = SAMPLE + "Orders/Ship/Shipment.cs"
        after = SAMPLE + "Orders/Ship/Delivery.cs"
        text = "using Elsa.Sample.Orders.Bill;\nnamespace Elsa.Sample.Orders.Ship; class Shipment;"
        self.assertEqual([], problems({**self.slices, after: text}, {**self.slices, before: text}, {after: before}))

    def test_code_above_the_slices_may_use_them(self):
        self.assertEqual([], problems({**self.slices, **source("Orders/Orders.cs", using="using Elsa.Sample.Orders.Bill;")}))


class InterfaceTests(unittest.TestCase):
    contract = source("Orders/IShipper.cs", "public interface IShipper;")

    def test_one_implementation_fails(self):
        head = {**self.contract, **source("Orders/Shipper.cs", "class Shipper : IShipper;"),
                **source("Orders/Desk.cs", "class Desk<T>(IShipper shipper) : IOther where T : IShipper;")}
        self.assertEqual(["IShipper has no proven consumer boundary. Use the class directly, document the "
                          "extension point or show the protected registration and denial tests."], problems(head))
        self.assertEqual([], problems(head, base=self.contract))

    def test_escaped_name_has_the_same_contract_identity(self):
        item, = findings(Layout(PROJECT | source("Orders/IOrders.cs", "public partial interface @IOrders;")))
        self.assertEqual(("interface", "IOrders"), (item.rule, item.subject))

    def test_a_partial_contract_or_generated_filename_is_not_proof_of_authorization(self):
        for name in ("Operation.cs", "Operation.Generated.cs"):
            with self.subTest(name=name):
                contract = source("Orders/" + name, "[Protected] public partial interface IOperation;")
                self.assertEqual(1, len(problems(contract)))

    def test_two_implementations_pass(self):
        head = {**self.contract, **source("Orders/Sea.cs", "class Sea(int size) : Base<int>, IShipper;"),
                **source("Orders/Air.cs", "class Air : IShipper\n{\n}")}
        self.assertEqual([], problems(head))

    def test_implementations_with_the_same_name_both_count(self):
        self.assertEqual([], problems({**self.contract, **source("Sea/Shipper.cs", "class Shipper : IShipper;"),
                                       **source("Air/Shipper.cs", "class Shipper : IShipper;")}))

    def test_an_extension_point_passes(self):
        self.assertEqual([], problems({**self.contract, f"{SAMPLE}EXTENSION_POINTS.md": "Implement `IShipper`."}))

    def test_types_that_share_a_base_count_as_implementations(self):
        base = {**self.contract, **source("Orders/Carrier.cs", "abstract class Carrier<T> : IShipper;"),
                **source("Orders/Sea.cs", "class Sea : Carrier<int>;")}
        self.assertEqual(1, len(problems(base)))
        self.assertEqual([], problems({**base, **source("Orders/Air.cs", "class Air : Carrier<int>;")}))

    def test_a_port_that_another_project_implements_passes(self):
        self.assertEqual([], problems({**self.contract, f"{OTHER}Sea/Elsa.Other.Sea.csproj": "<Project />",
                                       f"{OTHER}Sea/Ferry.cs": "namespace Elsa.Other.Sea;\nclass Ferry : IShipper;"}))


if __name__ == "__main__":
    unittest.main()
