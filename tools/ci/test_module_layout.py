import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest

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
        self.git("add", ".")
        self.git("-c", "user.name=Layout", "-c", "user.email=layout@example.invalid",
                 "commit", "--quiet", "-m", "Fixture")
        return self.git("rev-parse", "HEAD")

    def check_layout(self, expected, *args):
        script = Path(__file__).resolve().with_name("module_layout.py")
        result = subprocess.run([sys.executable, script, *args], cwd=self.repo, capture_output=True, text=True)
        self.assertEqual(expected, result.returncode, result.stderr or result.stdout)
        return result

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
        self.assertEqual(["IShipper has at most one implementation, in its own project, and is in no EXTENSION_POINTS.md. "
                          "Use the class itself."], problems(head))
        self.assertEqual([], problems(head, base=self.contract))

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
