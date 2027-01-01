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
from test_module_layout import protected_run, write_results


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

    def test_an_unchanged_shared_file_tracks_each_linked_owner_in_both_revisions(self):
        source = "engine/tests/Testing/Clock.cs"
        other = "engine/tests/Sqlite/Sqlite.Tests.csproj"
        linked = '<Project><ItemGroup><Compile Include="../Testing/Clock.cs" Link="Clock.cs" /></ItemGroup></Project>'
        base = self.commit({source: "class Clock {}", SECOND: linked, other: linked})
        head = self.commit({SECOND: '<Project/>'})
        self.assertEqual([SECOND, other], coverage.inventory(base)["files"][source]["projects"])
        report = coverage.inventory(head, base)
        self.assertEqual([other], report["files"][source]["projects"])
        self.assertIn(source, report["changed"])
        self.assertIn(other, report["selected"])

    def test_the_inventory_tracks_shared_files_in_root_and_host_tests_when_a_link_is_removed(self):
        source = "tests/Support/Clock.cs"
        fixture = "hosts/tests/Cli/Process.cs"
        host = "hosts/tests/Cli/Tests/Cli.Tests.csproj"
        root = "tests/Architecture/Architecture.Tests.csproj"
        base = self.commit({
            source: "class Clock {}", fixture: "class Process {}",
            root: '<Project><ItemGroup><Compile Include="../Support/Clock.cs" /></ItemGroup></Project>',
            host: '<Project><ItemGroup><Compile Include="../Process.cs" />'
                  '<Compile Include="../../../../tests/Support/Clock.cs" /></ItemGroup></Project>',
        })
        head = self.commit({host: '<Project><ItemGroup><Compile Include="../Process.cs" /></ItemGroup></Project>'})

        self.assertEqual([host, root], coverage.inventory(base)["files"][source]["projects"])
        report = coverage.inventory(head, base)
        self.assertEqual([root], report["files"][source]["projects"])
        self.assertEqual([host], report["files"][fixture]["projects"])
        self.assertIn(source, report["changed"])
        self.assertNotIn(fixture, report["changed"])

    def test_adding_or_removing_a_consumer_changes_the_inventory_without_replacing_the_owner(self):
        source = "engine/tests/Local/Clock.cs"
        project = "engine/tests/Local/Local.Tests.csproj"
        production = "engine/src/Runtime/Tick.cs"
        base = self.commit({source: "class Clock {}", project: TEST_PROJECT, production: "class Tick {}"})
        linked = self.commit({SECOND: '<Project><ItemGroup><Compile Include="../Local/Clock.cs" />'
                                      '<Compile Include="../../src/Runtime/Tick.cs" /></ItemGroup></Project>'})
        head = self.commit({SECOND: TEST_PROJECT})

        added = coverage.inventory(linked, base)
        files = added["files"]
        self.assertIn(source, added["changed"])
        self.assertEqual([project], files[source]["projects"])
        self.assertEqual([SECOND], files[source]["linkedConsumers"])
        self.assertEqual([ENGINE], files[production]["projects"])
        self.assertNotIn(production, added["changed"])

        removed = coverage.inventory(head, linked)
        self.assertIn(source, removed["changed"])
        self.assertEqual([project], removed["files"][source]["projects"])
        self.assertNotIn("linkedConsumers", removed["files"][source])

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

    def test_protected_results_follow_their_own_revision_and_do_not_replace_the_application_checks(self):
        source = "modules/Orders/src/Core/IOrders.cs"
        base = self.commit({source: "namespace Orders; public partial interface IOrders { Task SaveAsync(); }"})
        head = self.commit({"modules/Orders/src/Core/Change.cs": "namespace Orders; public class Change;"})
        before = write_results("before.trx", protected_run(base, CORE, "Orders.IOrders"))
        after = write_results("after.trx", protected_run(head, CORE, "Orders.IOrders"))

        def run(*options):
            output = io.StringIO()
            with contextlib.redirect_stdout(output):
                self.assertEqual(2, coverage.main(["--head", head, "--json", *options]))
            return json.loads(output.getvalue())

        full = run("--full", "--protected-results", after)
        self.assertEqual("Orders.IOrders", full["protected"][0]["contract"])
        self.assertEqual([], full["baseProtected"])
        self.assertIn("protected-operations: missing or stale result", full["incomplete"])
        delta = ["--base", base, "--base-protected-results", before]
        lost = run(*delta)
        self.assertCountEqual(["interface", "protection"],
                              [item["rule"] for item in lost["findings"] if item["path"] == source])
        retained = run(*delta, "--protected-results", after)
        self.assertEqual(full["protected"], retained["protected"])
        self.assertEqual("Orders.IOrders", retained["baseProtected"][0]["contract"])
        self.assertNotIn(source, [item["path"] for item in retained["findings"]])
        for args in (["--full", "--protected-results", before], ["--full", "--base-protected-results", before],
                     [*delta, "--protected-results", after, "--protected-results", after]):
            with self.subTest(args=args):
                self.assertTrue(any(gap.startswith("layout:") for gap in run(*args)["incomplete"]))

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

    def test_a_wire_model_used_by_studio_requires_both_client_and_journey_evidence(self):
        context = "modules/Orders/src/Orders/OrdersJsonContext.cs"
        response = "modules/Orders/src/Orders/List/ListOrdersResponse.cs"
        metadata = "modules/Orders/src/Core/OrderContracts.cs"
        base = self.commit({response: "record ListOrdersResponse(int TotalCount);",
                            metadata: "interface IOrders {}\npublic sealed record OrderSummary(string Name);",
                            context: "[JsonSerializable(typeof(ListOrdersResponse))]\n"
                                     "[JsonSerializable(typeof(OrderSummary))] class OrdersJsonContext {}"})
        head = self.commit({response: "record ListOrdersResponse(int Count);", metadata: "interface IOrders {}\npublic sealed record OrderSummary(string Label);"})
        report = coverage.inventory(head, base)
        self.assertEqual([], report["studio"]["affectedTests"])
        required = coverage.evidence_subjects(report)
        for area in ("generated-clients", "studio-journeys"):
            with self.subTest(area=area):
                self.assertIn(response, required[area])
                self.assertIn(metadata, required[area])

    def test_query_models_bound_by_the_endpoint_do_not_need_a_json_registration_to_affect_studio(self):
        folder = "modules/Orders/src/Orders/List/"
        query = folder + "ListOrdersRequest.cs"
        base = self.commit({query: "internal record ListOrdersRequest(int PageSize);",
                            folder + "ListOrdersEndpoint.cs":
                                "internal class ListOrdersEndpoint() : MinimalEndpoints.ApiEndpoint<\n"
                                "    ListOrdersRequest, Page<Order>> {}"})
        head = self.commit({query: "internal record ListOrdersRequest(int Limit);"})
        required = coverage.evidence_subjects(coverage.inventory(head, base))
        self.assertIn(query, required["generated-clients"])
        self.assertIn(query, required["studio-journeys"])

    def test_nested_contracts_reach_both_consumers_and_stop_at_the_module_boundary(self):
        root = "modules/Cart/src/"
        item = root + "Core/Item.cs"
        detail = root + "Core/Detail.cs"
        internal = root + "Core/InternalNote.cs"
        unrelated = "modules/Other/src/Core/Item.cs"
        base = self.commit({
            root + "Api/Checkout.cs": "class Checkout : ApiEndpoint<OrderRequest, string> {}",
            root + "Core/Requests.cs": "public record OrderRequest(IReadOnlyList<Item> Items);",
            item: "public record Item(Detail Data);",
            detail: 'public record Detail(Item? Related) { public string Label => "InternalNote"; }',
            internal: "class InternalNote {}",
            unrelated: "record Item();",
        })
        head = self.commit({item: "public record Item(Detail Value);", detail: "record Detail(); // InternalNote",
                            internal: "class InternalNote { }", unrelated: "record Item(string Value);"})
        required = coverage.evidence_subjects(coverage.inventory(head, base))
        for area in ("generated-clients", "studio-journeys"):
            self.assertEqual([detail, item], required[area])

    def test_contracts_use_imported_and_fully_qualified_types_across_project_boundaries(self):
        context = "modules/Orders/src/Api/Context.cs"
        imported = "foundation/Expressions/src/Core/Expression.cs"
        qualified = "engine/src/Core/Tasks.cs"
        nested = "foundation/Expressions/src/Core/Argument.cs"
        unrelated = "modules/Shipping/src/Core/Expression.cs"
        base = self.commit({
            context: "using Elsa.Expressions;\n[JsonSerializable(typeof(Expression))]\n"
                     "[JsonSerializable(typeof(IReadOnlyList<global::Elsa.Tasks.TaskData>))] class Context {}",
            imported: "namespace Elsa.Expressions;\npublic record Expression(Argument Value);",
            qualified: "namespace Elsa.Tasks;\npublic record TaskData(string Label);",
            nested: "namespace Elsa.Expressions;\npublic record Argument(string Text);",
            unrelated: "namespace Shipping;\npublic record Expression();",
        })
        head = self.commit({path: Path(path).read_text() + "\n" for path in (imported, qualified, nested, unrelated)})
        required = coverage.evidence_subjects(coverage.inventory(head, base))
        for area in ("generated-clients", "studio-journeys"):
            self.assertEqual(sorted([imported, qualified, nested]), required[area])

    def test_member_names_and_enum_values_do_not_reference_unrelated_types(self):
        context = "modules/Orders/src/Api/Context.cs"
        message = "engine/src/Core/Message.cs"
        kinds = "engine/src/Core/Kinds.cs"
        worker = "engine/src/Core/Worker.cs"
        base = self.commit({
            context: "[JsonSerializable(typeof(Engine.Result))] class Context {}",
            "engine/src/Core/Result.cs": "namespace Engine;\npublic record Result(string Message, State Status) "
                                         "{ public IReadOnlyList<string> Kinds { get; init; } }",
            "engine/src/Core/State.cs": "namespace Engine;\npublic enum State { Worker, Host }",
            message: "record Message();", kinds: "class Kinds {}", worker: "class Worker {}",
        })
        head = self.commit({path: Path(path).read_text() + "\n" for path in (message, kinds, worker)})
        self.assertEqual([], coverage.evidence_subjects(coverage.inventory(head, base))["generated-clients"])

    def test_a_nested_contract_can_use_a_file_local_alias(self):
        item = "modules/Cart/src/Core/Item.cs"
        base = self.commit({
            "modules/Cart/src/Api/Checkout.cs": "class Checkout : ApiEndpoint<OrderRequest, string> {}",
            "modules/Cart/src/Core/Requests.cs": "using Product = Cart.Core.Item;\n"
                                                "using Prices = System.Collections.Generic.IReadOnlyList<Cart.Core.Price>;\n"
                                                "namespace Cart.Core;\n"
                                                "public record OrderRequest(IReadOnlyList<Product> Items, Prices Values);",
            item: "namespace Cart.Core;\npublic record Item(string Data);",
            "modules/Cart/src/Core/Price.cs": "namespace Cart.Core;\npublic record Price(int Amount);",
        })
        price = "modules/Cart/src/Core/Price.cs"
        head = self.commit({item: "namespace Cart.Core;\npublic record Item(string Value);",
                            price: "namespace Cart.Core;\npublic record Price(double Amount);"})
        required = coverage.evidence_subjects(coverage.inventory(head, base))
        self.assertEqual([item, price], required["generated-clients"])
        self.assertEqual([item, price], required["studio-journeys"])

    def test_an_endpoint_can_bind_a_sibling_request_inside_its_containing_type(self):
        root = "modules/Orders/src/"
        item = root + "Core/Item.cs"
        unrelated = root + "Core/Unrelated.cs"
        base = self.commit({
            root + "Orders/Checkout.cs": "namespace Orders;\npublic static class Checkout {\n"
                                         "    public class Endpoint : ApiEndpoint<Request, string> {}\n"
                                         "    public record Request(Item Detail);\n}\n"
                                         "class Store { private record Request(Unrelated Other); }",
            item: "namespace Orders;\npublic record Item();",
            unrelated: "namespace Orders;\npublic record Unrelated();",
        })
        head = self.commit({path: Path(path).read_text() + "\n" for path in (item, unrelated)})
        required = coverage.evidence_subjects(coverage.inventory(head, base))
        for area in ("generated-clients", "studio-journeys"):
            self.assertEqual([item], required[area])

    def test_a_generic_contract_does_not_select_an_unrelated_private_list_or_other_arity(self):
        root = "modules/Orders/src/"
        store = root + "Core/Store.cs"
        pair = root + "Core/Pair.cs"
        item = root + "Core/Item.cs"
        models = root + "Core/Models.cs"
        base = self.commit({
            root + "Api/Context.cs": "namespace Orders;\n"
                                     "[JsonSerializable(typeof(List<Result<Item>>))] class Context {}",
            store: "namespace Orders;\nclass Store { private class List {} }",
            pair: "namespace Orders;\npublic record Result<T, U>(T Key, U Value);",
            models: "namespace Orders;\npublic record Result<T>(T Value);",
            item: "namespace Orders;\npublic record Item();",
        })
        head = self.commit({path: Path(path).read_text() + "\n" for path in (store, pair, models, item)})
        self.assertEqual([item, models], coverage.evidence_subjects(coverage.inventory(head, base))["generated-clients"])

    def test_a_qualified_contract_and_an_enum_default_do_not_select_unrelated_namesakes(self):
        namesake = "modules/Orders/src/Core/Result.cs"
        worker = "engine/src/Core/Worker.cs"
        base = self.commit({
            "modules/Orders/src/Api/Context.cs": "namespace Orders;\n"
                                                "[JsonSerializable(typeof(Engine.Result))] class Context {}",
            "engine/src/Core/Result.cs": "namespace Engine;\npublic record Result(State Status = State.Worker);",
            "engine/src/Core/State.cs": "namespace Engine;\npublic enum State { Worker, Host }",
            namesake: "namespace Orders;\npublic record Result();",
            worker: "namespace Engine;\npublic class Worker {}",
        })
        head = self.commit({path: Path(path).read_text() + "\n" for path in (namesake, worker)})
        self.assertEqual([], coverage.evidence_subjects(coverage.inventory(head, base))["generated-clients"])

    def test_unrelated_types_beside_an_endpoint_contract_do_not_pull_in_its_service(self):
        root = "modules/Orders/src/"
        store = root + "Core/OrderStore.cs"
        contracts = root + "Orders/Checkout.cs"
        base = self.commit({
            contracts: "class Checkout(OrderStore store) : ApiEndpoint<OrderRequest, string> {}\n"
                       "record OrderRequest(string Name);",
            store: "class OrderStore {}",
        })
        head = self.commit({store: "class OrderStore { }"})
        required = coverage.evidence_subjects(coverage.inventory(head, base))
        self.assertEqual([], required["generated-clients"])
        self.assertEqual([], required["studio-journeys"])

    def test_removing_a_nested_foundation_model_still_requires_evidence_for_both_consumers(self):
        folder = "foundation/Preferences/src/"
        model = folder + "Core/Setting.cs"
        context = folder + "Api/Context.cs"
        base = self.commit({model: "public record Setting(string Name);",
                            context: "[JsonSerializable(typeof(Options))] class Context {}",
                            folder + "Core/Options.cs": "record Options(Setting[] Settings);"})
        self.git("rm", model)
        head = self.commit({context: "class Context {}"})
        required = coverage.evidence_subjects(coverage.inventory(head, base))
        for area in ("generated-clients", "studio-journeys"):
            self.assertIn(model, required[area])

    def test_shared_studio_clients_require_journeys_even_without_a_local_studio_folder(self):
        paths = ["modules/Activities/src/Design/Api/Commands/ActivityUpgradeCommands.cs",
                 "foundation/Preferences/src/Api/Settings.cs", "foundation/Modularity/src/Api/Features.cs"]
        head = self.commit({path: "record Request();" for path in paths})
        required = coverage.evidence_subjects(coverage.inventory(head, self.head))
        self.assertEqual(sorted(paths), required["generated-clients"])
        self.assertEqual(sorted(paths), required["studio-journeys"])

    def test_layout_failure_keeps_the_reason_and_the_other_missing_results_in_the_report(self):
        head = self.commit({CORE: "<Project><RootNamespace>$(Unresolved)</RootNamespace></Project>"})
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            self.assertEqual(2, coverage.main(["--full", "--head", head, "--json"]))
        gaps = "\n".join(json.loads(output.getvalue())["incomplete"])
        self.assertIn(CORE, gaps)
        self.assertIn("cannot determine a single RootNamespace", gaps)
        self.assertIn("semantic: missing", gaps)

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

    def test_the_cli_follows_a_project_and_namespace_move_and_reports_a_lost_case(self):
        target = "tests/Orders/New.csproj"
        Path(SECOND).unlink()
        tip = self.commit({target: TEST_PROJECT})
        receipt = {"base": self.head, "head": tip, "mode": "change"}
        evidence = receipt | {"ruleSet": coverage.rule_set(),
            "checks": passed_checks(receipt["head"], receipt["base"]),
            "projectChanges": {SECOND: {"to": [target], "proof": "review/moved"}},
            "testMoves": {SECOND + "::Previous.read": {"to": target + "::Orders.read", "proof": "review/names"}},
            "tests": {self.head: {SHARED: suite("keep"), SECOND: suite("Previous.read")},
                      tip: {SHARED: suite("keep"), target: suite("Orders.read")}},
        }
        args = ["--base", self.head, "--head", tip, "--json", "--evidence", "tests.json"]
        for lost in (False, True):
            with self.subTest(lost=lost), mock.patch.object(coverage, "run_layout", return_value=receipt | {"findings": []}):
                if lost:
                    evidence["tests"][self.head][SECOND] = suite("Previous.read", "Previous.write")
                Path("tests.json").write_text(json.dumps(evidence))
                output = io.StringIO()
                with contextlib.redirect_stdout(output):
                    outcome = coverage.main(args)
                report = json.loads(output.getvalue())
                if lost:
                    self.assertEqual(2, outcome)
                    self.assertIn("Previous.write", " ".join(report["incomplete"]))
                else:
                    self.assertEqual(1, outcome)  # The unlisted project remains visible at its new location.
                    self.assertEqual([SECOND], report["projects"][target]["predecessors"])
                    self.assertEqual([], report["removedTests"])

    def test_tooling_and_studio_case_removals_are_visible_even_when_dotnet_discovery_is_unchanged(self):
        tool = "tools/ci/test_review.py"
        script = "tools/tests/owners.test.mjs"
        client = "studio/ui"
        ui = "studio/ui/src/button.test.ts"
        base = self.commit({tool: "def test_owner(): pass", script: 'test("owner", run)',
                            ui: 'test("save", run)', client + "/package.json": '{"name":"@elsa/ui","scripts":{"test":"vitest"}}'})
        tip = self.commit({tool: "# removed", script: "// removed", ui: "// removed"})
        report = coverage.inventory(tip, base)
        unchanged = {SHARED: suite("shared"), SECOND: suite("new")}
        evidence = {"mode": "change", "head": tip, "base": base, "tests": {base: unchanged, tip: unchanged}}
        self.assertIn(tool, " ".join(coverage.reconcile(report, evidence)))
        for commit, cases in ((base, ["keep", "remove"]), (tip, ["keep"])):
            evidence["tests"][commit] = unchanged | {name: suite(*cases) for name in [tool, client, script]}
        gaps = coverage.reconcile(report, evidence)
        for owner in [tool, client, script]:
            self.assertIn(owner + "::remove", " ".join(gaps))
        self.assertNotIn(ui, report["otherTestSuites"])

    def test_discovery_includes_embedded_self_tests_and_node_runners_outside_workspaces(self):
        python = "tools/ci/mutation_gate.py"
        node = "tools/versioning/test-generation.mjs"
        other = "tools/ux/test_activity_data.mjs"
        command = "tools/cli/validate.mjs"
        project = "tools/maps/Maps.csproj"
        runner = ".github/workflows/ci.yml"
        base = self.commit({
            python: "def self_test():\n    check('dropped mutation', 1)\n",
            node: "import test from 'node:test';", other: "import { test } from 'node:test';",
            command: "import { test } from 'node:test';", project: "<Project/>",
            runner: "run: dotnet run --project tools/maps -c Release --no-build -- filters-self-test\n",
        })
        Path(other).unlink()
        tip = self.commit({python: "def self_test(): pass"})
        report = coverage.inventory(tip, base)
        self.assertEqual({python, node, other, command, project}, set(report["previousOtherTestSuites"]))
        self.assertEqual({python, node, command, project}, set(report["otherTestSuites"]))
        common = {SHARED: suite("shared"), SECOND: suite("new"), node: suite("generation"),
                  command: suite("control"), project: suite("filters")}
        evidence = {"mode": "change", "head": tip, "base": base,
                    "tests": {base: common | {other: suite("select"), python: suite("keep", "dropped mutation")},
                              tip: common | {python: suite("keep")}}}
        gaps = coverage.reconcile(report, evidence)
        self.assertIn(python + "::dropped mutation", " ".join(gaps))
        self.assertIn(other + "::select", " ".join(gaps))

    def test_full_review_links_a_justification_and_rechecks_a_fix_without_claiming_release_authority(self):
        def run(head, **extra):
            receipt = {"head": head, "base": None, "mode": "full"}
            evidence = receipt | {"ruleSet": coverage.rule_set(), "tests": {head: {SHARED: suite("keep")}},
                                  "checks": passed_checks(head)} | extra
            Path("results.json").write_text(json.dumps(evidence))
            output = io.StringIO()
            with mock.patch.object(coverage, "run_layout", return_value=receipt | {"findings": []}), \
                    contextlib.redirect_stdout(output):
                outcome = coverage.main(["--full", "--head", head, "--json", "--evidence", "results.json"])
            return outcome, json.loads(output.getvalue())

        outcome, report = run(self.base)
        self.assertEqual(1, outcome)
        self.assertEqual(1, report["open"])
        self.assertEqual("open", report["findings"][0]["disposition"])
        key = report["findings"][0]["id"]
        review = {"status": "justified", "head": self.base, "proof": "review/32",
                  "reviewer": "reviewer", "reason": "The package is exercised in a standalone build"}
        outcome, report = run(self.base, reviews={key: review})
        self.assertEqual(0, outcome)
        self.assertIn("release authorization", report["scope"])
        self.assertEqual("justified", report["findings"][0]["disposition"])
        self.assertEqual(2, run(self.base, reviews=[])[0])
        self.assertEqual(2, run(self.base, ruleSet="obsolete")[0])
        self.assertEqual(2, run(self.base, tests={})[0])
        Path(SECOND).unlink()
        fixed = self.commit({"Elsa.Server.slnx": solution(CORE, ACTORS, ENGINE, SHARED, FIRST)})
        self.assertEqual(2, run(fixed, reviews={key: review})[0])
        outcome, report = run(fixed)
        self.assertEqual((0, []), (outcome, report["findings"]))
        skipped = suite("keep") | {"skipped": ["keep"]}
        self.assertEqual(2, run(fixed, tests={fixed: {SHARED: skipped}})[0])
        stale = passed_checks(fixed)
        stale["semantic"].update(mode="change", base=self.base, ruleSet="obsolete")
        self.assertEqual(2, run(fixed, checks=stale)[0])

    def test_the_complete_cli_distinguishes_open_and_clean_from_unexamined(self):
        for base, expected in ((self.base, 1), (self.head, 0)):
            receipt = {"base": base, "head": self.head, "mode": "change"}
            layout = receipt | {"findings": []}
            evidence = receipt | {"ruleSet": coverage.rule_set(), "checks": passed_checks(receipt["head"], receipt["base"])}
            current = {SHARED: suite("keep"), SECOND: suite("new")}
            evidence["tests"] = {base: {SHARED: suite("keep")}, self.head: current}
            Path("results.json").write_text(json.dumps(evidence))
            output = io.StringIO()
            args = ["--base", base, "--head", self.head, "--json", "--evidence", "results.json"]
            with self.subTest(base=base), mock.patch.object(coverage, "run_layout", return_value=layout), \
                    contextlib.redirect_stdout(output):
                self.assertEqual(expected, coverage.main(args))
                self.assertEqual(["clean", "open"][expected], json.loads(output.getvalue())["outcome"])


def passed_checks(head, base=None):
    subjects = coverage.evidence_subjects(coverage.inventory(head, base))
    return {name: {"status": "passed", "head": head, "proof": f"{name}.trx", "examined": 1,
                   "subjects": subjects.get(name, [])}
            for name in coverage.CHECKS}


def suite(*cases, observations=()):
    return {"status": "passed", "proof": "results.trx", "count": len(cases), "cases": list(cases), "observations": list(observations)}


def observation(case, provider, value="cancelled", assertion="no result committed"):
    return {"cases": [case], "input": value, "assertion": assertion, "risk": provider}


class ReconciliationTests(unittest.TestCase):
    def setUp(self):
        self.base = "a" * 40
        self.head = "b" * 40
        self.report = {"base": self.base, "head": self.head, "mode": "change",
                       "previousProjects": {SHARED: {"test": True}, CORE: {"test": False}},
                       "projects": {SHARED: {"test": True}, CORE: {"test": False}}}
        self.old = suite("cancel(1)", "cancel(2)", "keep", observations=[
            observation("cancel(1)", "SQLite"), observation("cancel(2)", "PostgreSQL")])
        self.new = suite("cancel_by_provider", "keep", observations=[
            observation("cancel_by_provider", "SQLite"), observation("cancel_by_provider", "PostgreSQL")])
        self.group = {"behavior": "Cancellation before storage", "proof": "review/11",
                      "removed": [SHARED + "::cancel(1)", SHARED + "::cancel(2)"],
                      "survivors": [SHARED + "::cancel_by_provider"]}
        self.evidence = {"base": self.base, "head": self.head, "mode": "change",
                         "tests": {self.base: {SHARED: self.old}, self.head: {SHARED: self.new}},
                         "retirements": [self.group]}

    def problems(self):
        return "\n".join(coverage.reconcile(self.report, self.evidence))

    def test_one_record_covers_both_providers_and_the_unchanged_test_needs_no_form(self):
        self.assertEqual("", self.problems())
        self.assertEqual(self.group["removed"], self.report["removedTests"])
        self.assertEqual(1, self.report["retainedTestCount"])
        self.assertEqual([("cancel(1)", "SQLite"), ("cancel(2)", "PostgreSQL")],
                         [(item["case"].split("::")[-1], item["risk"]) for item in self.report["removalProof"]])
        for item in self.report["removalProof"]:
            self.assertEqual([SHARED + "::cancel_by_provider"], item["survivors"])
            self.assertEqual(("cancelled", "no result committed"), (item["input"], item["assertion"]))

    def test_a_group_cannot_drop_a_case_or_name_every_case_with_a_wildcard(self):
        self.group["removed"].pop()
        self.assertIn("cancel(2)", self.problems())
        self.group["removed"] = ["*"]
        self.assertIn("cancel(1)", self.problems())

    def test_surviving_proof_must_cover_the_actual_provider_input_and_assertion(self):
        for key in ("risk", "input", "assertion"):
            with self.subTest(key=key):
                item = self.new["observations"][1]
                prior = item[key]
                item[key] = "different"
                self.assertIn("PostgreSQL", self.problems())
                item[key] = prior

    def test_same_test_name_with_a_different_provider_still_loses_coverage(self):
        self.evidence["tests"][self.head][SHARED] = self.old | {"observations": [
            observation("cancel(1)", "MySQL"), observation("cancel(2)", "PostgreSQL")]}
        self.evidence["retirements"] = []
        self.assertIn("cancel(1)", self.problems())
        self.assertNotIn(SHARED + "::cancel(2)", self.report["removedTests"])

    def test_one_explicit_retirement_decision_can_remove_a_behavior(self):
        self.group.pop("survivors")
        self.assertIn("decision", self.problems())
        self.group["decision"] = "The engine no longer supports cancelling this operation"
        self.assertEqual("", self.problems())
        self.assertEqual([self.group["decision"]] * 2, [item["decision"] for item in self.report["removalProof"]])
        self.group["proof"] = "  "
        self.assertIn("proof", self.problems())

    def test_unavailable_discovery_or_stale_proof_never_means_zero_removals(self):
        for change in ({"head": self.base}, {"tests": {}}, {"tests": {self.head: {SHARED: self.new}}}):
            with self.subTest(change=change):
                self.assertTrue(coverage.reconcile(self.report, self.evidence | change))
        for change in ({"status": "failed"}, {"count": 4}, {"cases": ["keep", "keep", "cancel(1)"]}, {"proof": ""},
                       {"cases": []}, {"count": True}, {"cases": ["*"]}):
            with self.subTest(change=change):
                self.evidence["tests"][self.base][SHARED] = self.old | change
                self.assertIn(SHARED, self.problems())

    def test_empty_inventories_do_not_amount_to_a_clean_review(self):
        with self.assertRaisesRegex(ValueError, "No test suites"):
            coverage.test_inventory({CORE: {"test": False}}, [], {}, self.head)

    def test_a_wholly_skipped_suite_does_not_count_as_exercised(self):
        self.old["skipped"] = self.old["cases"]
        self.new["skipped"] = self.new["cases"]
        self.assertIn("all cases skipped", self.problems())

    def test_skipped_or_unknown_cases_cannot_be_surviving_proof(self):
        self.new["skipped"] = ["cancel_by_provider"]
        self.assertIn("cancel_by_provider", self.problems())
        self.group["survivors"] = [SHARED + "::missing"]
        self.assertIn("missing", self.problems())

    def test_duplicate_retirements_or_a_retained_case_in_a_group_are_errors(self):
        self.evidence["retirements"].append(self.group)
        self.assertIn("cancel(1)", self.problems())
        self.evidence["retirements"].pop()
        self.group["removed"].append(SHARED + "::keep")
        self.assertIn("keep", self.problems())

    def test_a_move_tracks_the_same_cases_once_even_when_the_project_splits(self):
        self.report["projects"] = {SECOND: {"test": True}, FIRST: {"test": True}, ENGINE: {"test": False}}
        self.evidence["tests"][self.head] = {SECOND: suite("keep"),
            FIRST: suite("cancel(1)", "cancel(2)", observations=self.old["observations"])}
        self.evidence["retirements"] = []
        self.evidence["projectChanges"] = {
            SHARED: {"to": [SECOND, FIRST], "proof": "review/split"},
            CORE: {"to": [], "proof": "review/removal", "reason": "The standalone feature was retired"}}
        self.assertEqual("", self.problems())
        self.assertEqual([ENGINE], self.report["addedProjects"])
        self.assertEqual([CORE], self.report["retiredProjects"])
        self.assertEqual([SHARED], self.report["projects"][FIRST]["predecessors"])
        self.assertEqual(3, self.report["retainedTestCount"])
        self.evidence["tests"][self.head][FIRST] = suite("keep", "cancel(1)", "cancel(2)",
                                                         observations=self.old["observations"])
        self.assertIn("keep", self.problems())

    def test_a_missing_project_mapping_or_a_stale_target_is_reported_by_name(self):
        del self.report["projects"][CORE]
        self.assertIn(CORE, self.problems())
        self.evidence["projectChanges"] = {CORE: {"to": [FIRST], "proof": "review/12"}}
        self.assertIn(FIRST, self.problems())
        self.evidence["projectChanges"] = {CORE: {"to": [], "proof": "review/12"}}
        self.assertIn(CORE, self.problems())

    def test_an_explicit_move_needs_a_real_destination_proof_and_the_same_observations(self):
        self.evidence["retirements"] = []
        self.evidence["tests"][self.head][SHARED] = suite("cancel(2)", "renamed", "keep", observations=[
            observation("cancel(2)", "PostgreSQL"), observation("renamed", "SQLite")])
        move = {"to": SHARED + "::renamed", "proof": "review/rename"}
        self.evidence["testMoves"] = {SHARED + "::cancel(1)": move}
        self.assertEqual("", self.problems())
        for change in ({"to": SHARED + "::missing"}, {"proof": " "}, {"to": SHARED + "::keep"}):
            with self.subTest(change=change):
                self.evidence["testMoves"] = {SHARED + "::cancel(1)": move | change}
                self.assertIn("cancel(1)", self.problems())

    def test_a_group_requires_the_original_observations_even_for_a_retired_behavior(self):
        self.group.pop("survivors")
        self.group["decision"] = "The engine no longer supports cancelling this operation"
        self.old["observations"].pop()
        self.assertIn("cancel(2)", self.problems())

    def test_two_predecessors_cannot_silently_count_one_survivor_twice(self):
        self.report["previousProjects"][FIRST] = {"test": True}
        observed = observation("keep", "SQLite")
        self.old["observations"].append(observed)
        self.new["observations"].append(observed)
        self.evidence["tests"][self.base][FIRST] = suite("keep", observations=[observed])
        self.evidence["projectChanges"] = {FIRST: {"to": [SHARED], "proof": "review/merge"}}
        self.assertIn("keep", self.problems())
        self.evidence["retirements"].append({"behavior": "Cancellation before storage", "proof": "review/merged",
                                              "removed": [FIRST + "::keep"], "survivors": [SHARED + "::keep"]})
        self.assertEqual("", self.problems())
        self.assertIn(FIRST + "::keep", self.report["removedTests"])
        self.assertNotIn(SHARED + "::keep", self.report["removedTests"])


class ProducerTests(unittest.TestCase):
    def setUp(self):
        self.report = {"head": "b" * 40, "mode": "change", "base": "a" * 40,
                       "ruleSet": "test-version", "files": {CORE: {"blob": "c" * 40}, ENGINE: {"blob": "d" * 40}}, "findings": [],
                       "studio": {"affectedTests": []}, "changed": []}
        self.layout = {key: self.report[key] for key in ("head", "base", "mode")}
        self.layout["findings"] = [{"path": CORE, "rule": "namespace", "owner": CORE,
                                    "subject": "Order", "observed": "Old", "advice": "Use Orders"}]
        self.evidence = {key: self.report[key] for key in ("head", "base", "mode", "ruleSet")}
        self.evidence["checks"] = {
            name: {"status": "passed", "head": self.report["head"], "proof": f"results/{name}.txt", "examined": 1}
            for name in ("semantic", "core-dependencies", "installed-consumer", "protected-operations", "stored-contracts",
                         "dependencies", "hosts", "execution", "performance", "providers", "generated-clients", "studio-journeys")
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

    def test_the_rule_identifier_changes_with_the_transitive_selection_policy(self):
        original = Path.read_text
        previous = coverage.rule_set()

        def read(path, **args):
            source = original(path, **args)
            return source + "\\n# fixture policy" if path.name == "change_scope.py" else source

        with mock.patch.object(Path, "read_text", read):
            self.assertNotEqual(previous, coverage.rule_set())

    def test_a_receipt_cannot_contradict_its_parent_scope(self):
        for key, stale in [("mode", "full"), ("base", None), ("ruleSet", "obsolete")]:
            with self.subTest(key=key):
                self.evidence["checks"]["semantic"][key] = stale
                self.assertIn("semantic", " ".join(coverage.producer_results(self.report, self.layout, self.evidence)))
                del self.evidence["checks"]["semantic"][key]

    def test_composed_dotnet_hosts_studio_extensions_and_embedded_endpoints_are_in_scope(self):
        for name, path in [
            ("hosts", "studio/src/apps/Elsa.Studio.Workbench.Host/StudioFeatureAssemblies.cs"),
            ("studio-journeys", "studio/src/apps/Elsa.Studio.Workbench.Host/Program.cs"),
            ("studio-journeys", "modules/Secrets/studio/Elsa.Studio.Secrets/SecretsStudioFeature.cs"),
            ("generated-clients", "modules/Secrets/src/Elsa.Secrets/Management/Rotate/RotateSecretEndpoint.cs"),
            ("generated-clients", "modules/Secrets/src/Elsa.Secrets/Management/Rotate/RotateSecretApiRequest.cs"),
            ("generated-clients", "modules/Secrets/src/Elsa.Secrets/SecretsJsonContext.cs"),
        ]:
            with self.subTest(name=name, path=path):
                self.report["changed"] = [path]
                check = {"status": "inapplicable", "head": self.report["head"], "reason": "No pnpm input",
                         "reviewer": "reviewer", "proof": "review/9"}
                evidence = self.evidence | {"checks": self.evidence["checks"] | {name: check}}
                self.assertIn(name, " ".join(coverage.producer_results(self.report, self.layout, evidence)))

    def test_internal_requests_and_test_doubles_are_not_generated_client_inputs_by_name_alone(self):
        self.report["changed"] = ["engine/tests/Model/TestActivities/SendHttpRequest.cs",
                                  "modules/Integrations/src/Sdk/Elsa.Integrations.Sdk.Testing/CannedHttpResponse.cs",
                                  "foundation/Actors/src/Core/RetainedRootResponse.cs"]
        self.assertEqual([], coverage.evidence_subjects(self.report)["generated-clients"])

    def test_a_backend_test_in_the_api_module_does_not_change_the_client_contract(self):
        self.report["changed"] = ["foundation/Api/tests/Compatibility/Tests/CompatibilityJsonTests.cs"]
        for name in ("generated-clients", "studio-journeys"):
            self.evidence["checks"][name] = {
                "status": "inapplicable", "head": self.report["head"], "reason": "Only a test changed",
                "reviewer": "reviewer", "proof": "review/9"}
        self.assertEqual([], coverage.producer_results(self.report, self.layout, self.evidence))

    def test_documentation_in_runtime_or_studio_folders_allows_a_reviewed_reason(self):
        self.report["changed"] = ["engine/src/Persistence/Sqlite/README.md", "studio/README.md", "hosts/README.md"]
        for name in ("execution", "providers", "performance", "studio-journeys", "hosts"):
            with self.subTest(name=name):
                check = {"status": "inapplicable", "head": self.report["head"], "reason": "Only prose changed",
                         "reviewer": "reviewer", "proof": "review/9"}
                evidence = self.evidence | {"checks": self.evidence["checks"] | {name: check}}
                self.assertEqual([], coverage.producer_results(self.report, self.layout, evidence))

    def test_one_provider_receipt_needs_to_name_each_changed_provider_it_covers(self):
        sqlite = "engine/src/Persistence/Sqlite/SqliteFileStore.cs"
        postgres = "engine/src/Persistence/EntityFrameworkCore/PostgreSqlCommitDialect.cs"
        self.report["changed"] = [sqlite, postgres]
        check = self.evidence["checks"]["providers"]
        check["subjects"] = [sqlite]
        self.assertIn(postgres, " ".join(coverage.producer_results(self.report, self.layout, self.evidence)))
        check["subjects"].append(postgres)
        self.assertFalse(any("providers" in gap for gap in coverage.producer_results(self.report, self.layout, self.evidence)))

    def test_a_passing_summary_cannot_mask_one_stale_provider_or_missing_consumer(self):
        for name in ("providers", "hosts", "generated-clients", "studio-journeys"):
            with self.subTest(name=name):
                check = self.evidence["checks"][name]
                check["head"] = self.report["base"]
                self.assertIn(name, " ".join(coverage.producer_results(self.report, self.layout, self.evidence)))
                check["head"] = self.report["head"]

    def test_inapplicable_is_limited_to_reviewed_change_risks_and_cannot_waive_a_required_suite(self):
        check = {"status": "inapplicable", "head": self.report["head"], "reason": "No Studio inputs",
                 "reviewer": "reviewer", "proof": "review/9"}
        for name in ("studio-journeys", "protected-operations", "stored-contracts"):
            with self.subTest(name=name):
                checks = self.evidence["checks"] | {name: check}
                problems = coverage.producer_results(self.report, self.layout, self.evidence | {"checks": checks})
                self.assertEqual(name == "studio-journeys", not problems)
        self.evidence["checks"]["studio-journeys"] = check
        for key in ("reason", "reviewer", "proof"):
            with self.subTest(key=key):
                original = check.pop(key)
                self.assertIn("studio-journeys", " ".join(coverage.producer_results(self.report, self.layout, self.evidence)))
                check[key] = original
        self.report["studio"]["affectedTests"] = ["studio/ui"]
        self.assertIn("studio-journeys", " ".join(coverage.producer_results(self.report, self.layout, self.evidence)))
        for record in (self.report, self.layout, self.evidence):
            record.update(mode="full", base=None)
        self.report["studio"]["affectedTests"] = []
        self.assertIn("studio-journeys", " ".join(coverage.producer_results(self.report, self.layout, self.evidence)))

    def test_a_passed_check_can_still_report_an_open_diagnostic(self):
        finding = self.layout["findings"][0] | {"rule": "ELSAARCH004"}
        self.evidence["checks"]["semantic"]["findings"] = [finding]
        self.assertEqual([], coverage.producer_results(self.report, self.layout, self.evidence))
        self.assertIn(finding, self.report["findings"])
        self.evidence["checks"]["semantic"]["findings"] = [{"path": "missing.cs"}]
        self.assertIn("semantic", " ".join(coverage.producer_results(self.report, self.layout, self.evidence)))

    def test_an_exception_names_one_current_observation_and_cannot_follow_changed_code(self):
        self.report["findings"] = [self.layout["findings"][0].copy()]
        self.assertEqual([], coverage.review_findings(self.report, self.evidence))
        finding = self.report["findings"][0]
        self.assertEqual("open", finding["disposition"])
        review = {"status": "justified", "head": self.report["head"], "proof": "review/3",
                  "reviewer": "reviewer", "reason": "The host owns the integration"}
        self.evidence["reviews"] = {finding["id"]: review}
        self.assertEqual([], coverage.review_findings(self.report, self.evidence))
        self.assertEqual("justified", finding["disposition"])
        self.assertEqual("review/3", finding["review"]["proof"])
        self.report["files"][CORE]["blob"] = "e" * 40
        self.assertTrue(coverage.review_findings(self.report, self.evidence))
        self.assertEqual("open", finding["disposition"])
        self.assertNotIn("review", finding)

    def test_neither_a_live_failure_nor_a_missing_owner_can_be_signed_off_as_fixed(self):
        for owner in (None, CORE):
            self.report["findings"] = [self.layout["findings"][0] | {"owner": owner}]
            coverage.review_findings(self.report, self.evidence)
            finding = self.report["findings"][0]
            for status in ("fixed", "justified"):
                with self.subTest(owner=owner, status=status):
                    if owner and status == "justified":
                        continue
                    review = {"status": status, "head": self.report["head"], "proof": "review/3",
                              "reviewer": "reviewer", "reason": "Already fixed"}
                    problems = coverage.review_findings(self.report, self.evidence | {"reviews": {finding["id"]: review}})
                    self.assertTrue(problems)
                    self.assertEqual("open", finding["disposition"])

    def test_empty_unavailable_or_skipped_suites_are_incomplete(self):
        check = self.evidence["checks"]["protected-operations"]
        for change in ({"status": "skipped"}, {"status": "unavailable"}, {"examined": 0},
                       {"examined": True}, {"proof": "  "}, {"status": "failed"}):
            with self.subTest(change=change):
                evidence = self.evidence | {"checks": self.evidence["checks"] | {"protected-operations": check | change}}
                problems = coverage.producer_results(self.report, self.layout | {"findings": []}, evidence)
                self.assertTrue(any("protected-operations" in problem for problem in problems))
