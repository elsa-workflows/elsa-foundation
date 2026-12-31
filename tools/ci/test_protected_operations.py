"""The registered service, compiled methods and observed calls must agree."""

import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from xml.etree import ElementTree

import protected_operations as check
from test_module_layout import protected_run, write_results
from test_results import NS


class ProtectedOperationTests(unittest.TestCase):
    def setUp(self):
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.path = Path(directory.name) / "operations.trx"
        self.owner = ("modules/Orders/src/Core/Orders.csproj", "Orders.IOrders")
        self.assemblies = {self.owner: self.path.parent.resolve() / "Orders.Tests.dll"}
        self.inventory = dict(head="merge", project=self.owner[0], contract=self.owner[1],
                              operations=["SaveAsync", "FindAsync"], attempts=[])
        self.baselines = self.path.parent / "baselines"
        folder = self.baselines / "Orders"
        folder.mkdir(parents=True)
        (folder / "PublicAPI.Shipped.txt").write_text("")
        (folder / "PublicAPI.Unshipped.txt").write_text("\n".join([
            "Orders.IOrders.SaveAsync() -> System.Threading.Tasks.Task!",
            "Orders.IOrders.FindAsync() -> System.Threading.Tasks.Task<string?>!",
            "Orders.IOrders.Can.get -> Orders.IOrdersPermissions!",
            "Orders.IOrdersPermissions",
            "Orders.IOrdersPermissions.SaveAsync() -> System.Threading.Tasks.Task<bool>!",
            "Orders.IOrdersPermissions.FindAsync() -> System.Threading.Tasks.Task<bool>!",
        ]))

    def verify(self):
        return check.verify(self.path, "merge", self.assemblies, self.baselines)

    def report(self, methods=("SaveAsync", "FindAsync"), *, inventories=None, extra=()):
        rows = [row for method in methods for row in protected_run("merge", *self.owner, operation=method)]
        rows.extend(extra)
        write_results(self.path, rows)
        tree = ElementTree.parse(self.path)
        results = tree.find("t:Results", NS)
        for index, result in enumerate(results):
            result.set("testId", f"test-{index}")
        tag = "{" + NS["t"] + "}"
        entries = [self.inventory] if inventories is None else inventories
        for index, entry in enumerate(entries):
            result = ElementTree.SubElement(results, tag + "UnitTestResult", outcome="Passed",
                                            testId=f"inventory-{index}", executionId=f"inventory-{index}")
            output = ElementTree.SubElement(result, tag + "Output")
            ElementTree.SubElement(output, tag + "StdOut").text = check.INVENTORY + json.dumps(entry)
        definitions = ElementTree.SubElement(tree.getroot(), tag + "TestDefinitions")
        for result, row in zip(results, rows + entries, strict=True):
            owner = row["project"], row["contract"]
            test = ElementTree.SubElement(definitions, tag + "UnitTest", id=result.get("testId"))
            ElementTree.SubElement(test, tag + "Execution", id=result.get("executionId"))
            ElementTree.SubElement(test, tag + "TestMethod", codeBase=str(self.assemblies.get(owner, "unknown.dll")))
        tree.find("t:ResultSummary/t:Counters", NS).attrib.update(total=str(len(results)), passed=str(len(results)))
        tree.write(self.path)
        return tree

    def second_service(self):
        owner = ("modules/Billing/src/Core/Billing.csproj", "Billing.IInvoices")
        self.assemblies[owner] = self.path.parent.resolve() / "Billing.Tests.dll"
        billing = self.baselines / "Billing"
        billing.mkdir()
        for api in (self.baselines / "Orders").iterdir():
            (billing / api.name).write_text(api.read_text().replace("Orders.IOrders", owner[1]))
        inventory = dict(self.inventory, project=owner[0], contract=owner[1])
        cases = [row for method in inventory["operations"] for row in protected_run("merge", *owner, operation=method)]
        return inventory, cases

    def test_each_project_must_supply_its_inventory_and_all_four_cases_per_operation(self):
        inventory, cases = self.second_service()
        self.report()
        with self.assertRaisesRegex(ValueError, "Missing compiled contracts.*Billing"):
            self.verify()
        inventories = [self.inventory, inventory]
        self.report(inventories=inventories, extra=cases[:-1])
        with self.assertRaisesRegex(ValueError, "grant and denial"):
            self.verify()
        self.report(inventories=inventories, extra=cases)
        self.assertEqual(4, self.verify())

    def test_another_assembly_cannot_supply_the_inventory_or_an_authorization_case(self):
        inventory, cases = self.second_service()
        billing = self.assemblies[inventory["project"], inventory["contract"]]
        for test_id in ("inventory-0", "test-0"):
            with self.subTest(test_id=test_id):
                tree = self.report(inventories=[self.inventory, inventory], extra=cases)
                method = tree.find(f"t:TestDefinitions/t:UnitTest[@id='{test_id}']/t:TestMethod", NS)
                method.set("codeBase", str(billing))
                tree.write(self.path)
                with self.assertRaisesRegex(ValueError, "Wrong test assembly"):
                    self.verify()

    def test_a_result_must_match_the_execution_in_its_definition(self):
        tree = self.report()
        tree.find("t:TestDefinitions/t:UnitTest/t:Execution", NS).set("id", "run-1")
        tree.write(self.path)
        with self.assertRaisesRegex(ValueError, "own execution"):
            self.verify()

    def test_a_generated_view_cannot_disappear_or_change_its_signature(self):
        self.report()
        api = self.baselines / "Orders/PublicAPI.Unshipped.txt"
        api.write_text(api.read_text().replace("Permissions.SaveAsync()", "Permissions.SaveAsync(int number)"))
        with self.assertRaisesRegex(ValueError, "Generated API mismatch"):
            self.verify()

    def test_try_carries_the_nullable_result_and_requires_its_own_baseline(self):
        self.inventory["attempts"] = ["FindAsync"]
        self.report()
        with self.assertRaisesRegex(ValueError, "Generated API mismatch"):
            self.verify()
        api = self.baselines / "Orders/PublicAPI.Unshipped.txt"
        api.write_text(api.read_text() + "\nOrders.IOrdersAttempts\nOrders.IOrders.Try.get -> Orders.IOrdersAttempts!\n"
                       "Orders.IOrdersAttempts.FindAsync() -> System.Threading.Tasks.Task<"
                       "Elsa.Foundation.Identity.Core.Authorization.AuthorizationAttempt<string?>!>!\n")
        self.assertEqual(2, self.verify())

    def test_all_methods_have_a_separate_passing_case_for_each_registration_and_decision(self):
        self.report()
        self.assertEqual(2, self.verify())

    def test_missing_and_retired_methods_do_not_cancel_each_other_out(self):
        self.report(("FindAsync", "RetiredAsync"))
        with self.assertRaisesRegex(ValueError, "SaveAsync.*RetiredAsync"):
            self.verify()

    def test_a_passing_subset_cannot_replace_the_compiled_inventory(self):
        self.report(("SaveAsync",))
        with self.assertRaisesRegex(ValueError, "FindAsync"):
            self.verify()

    def test_the_contract_list_cannot_disappear_or_change_owner(self):
        for entries in ([], [self.inventory, self.inventory], [dict(self.inventory, project="other")],
                        [dict(self.inventory, contract="Orders.IMissing")]):
            with self.subTest(entries=entries), self.assertRaisesRegex(ValueError, "contract"):
                self.report(inventories=entries)
                self.verify()

    def test_the_inventory_cannot_be_reused_from_the_source_branch(self):
        self.report(inventories=[dict(self.inventory, head="source")])
        with self.assertRaisesRegex(ValueError, "tested revision"):
            self.verify()

    def test_methods_need_distinct_names_until_the_report_can_disambiguate_overloads(self):
        for names in ([], [""], "SaveAsync", ["SaveAsync", "SaveAsync"], [["NotAString"]]):
            with self.subTest(names=names), self.assertRaisesRegex(ValueError, "distinct"):
                self.report(inventories=[dict(self.inventory, operations=names)])
                self.verify()

    def test_a_retried_case_does_not_count_as_another_test(self):
        for key in ("testId", "executionId"):
            tree = self.report()
            results = tree.findall("t:Results/t:UnitTestResult", NS)
            results[4].set(key, results[0].get(key))
            tree.write(self.path)
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "distinct|execution"):
                self.verify()


if __name__ == "__main__":
    unittest.main()
