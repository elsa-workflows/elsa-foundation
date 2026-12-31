"""The registered service, compiled methods and observed calls must agree."""

import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch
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
        services = patch.object(check, "CONTRACTS", {self.owner})
        services.start()
        self.addCleanup(services.stop)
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

    def report(self, methods=("SaveAsync", "FindAsync"), *, inventories=None):
        rows = [row for method in methods for row in protected_run("merge", *self.owner, operation=method)]
        write_results(self.path, rows)
        tree = ElementTree.parse(self.path)
        results = tree.find("t:Results", NS)
        for index, result in enumerate(results):
            result.set("testId", f"test-{index}")
        tag = "{" + NS["t"] + "}"
        for index, entry in enumerate([self.inventory] if inventories is None else inventories):
            result = ElementTree.SubElement(results, tag + "UnitTestResult", outcome="Passed",
                                            testId=f"inventory-{index}", executionId=f"inventory-{index}")
            output = ElementTree.SubElement(result, tag + "Output")
            ElementTree.SubElement(output, tag + "StdOut").text = check.INVENTORY + json.dumps(entry)
        tree.find("t:ResultSummary/t:Counters", NS).attrib.update(total=str(len(results)), passed=str(len(results)))
        tree.write(self.path)
        return tree

    def test_a_generated_view_cannot_disappear_or_change_its_signature(self):
        self.report()
        api = self.baselines / "Orders/PublicAPI.Unshipped.txt"
        api.write_text(api.read_text().replace("Permissions.SaveAsync()", "Permissions.SaveAsync(int number)"))
        with self.assertRaisesRegex(ValueError, "Generated API mismatch"):
            check.verify(self.path, "merge", self.baselines)

    def test_try_carries_the_nullable_result_and_requires_its_own_baseline(self):
        self.inventory["attempts"] = ["FindAsync"]
        self.report()
        with self.assertRaisesRegex(ValueError, "Generated API mismatch"):
            check.verify(self.path, "merge", self.baselines)
        api = self.baselines / "Orders/PublicAPI.Unshipped.txt"
        api.write_text(api.read_text() + "\nOrders.IOrdersAttempts\nOrders.IOrders.Try.get -> Orders.IOrdersAttempts!\n"
                       "Orders.IOrdersAttempts.FindAsync() -> System.Threading.Tasks.Task<"
                       "Elsa.Foundation.Identity.Core.Authorization.AuthorizationAttempt<string?>!>!\n")
        self.assertEqual(2, check.verify(self.path, "merge", self.baselines))

    def test_all_methods_have_a_separate_passing_case_for_each_registration_and_decision(self):
        self.report()
        self.assertEqual(2, check.verify(self.path, "merge", self.baselines))

    def test_missing_and_retired_methods_do_not_cancel_each_other_out(self):
        self.report(("FindAsync", "RetiredAsync"))
        with self.assertRaisesRegex(ValueError, "SaveAsync.*RetiredAsync"):
            check.verify(self.path, "merge", self.baselines)

    def test_a_passing_subset_cannot_replace_the_compiled_inventory(self):
        self.report(("SaveAsync",))
        with self.assertRaisesRegex(ValueError, "FindAsync"):
            check.verify(self.path, "merge", self.baselines)

    def test_the_contract_list_cannot_disappear_or_change_owner(self):
        for entries in ([], [self.inventory, self.inventory], [dict(self.inventory, project="other")],
                        [dict(self.inventory, contract="Orders.IMissing")]):
            with self.subTest(entries=entries), self.assertRaisesRegex(ValueError, "contract"):
                self.report(inventories=entries)
                check.verify(self.path, "merge", self.baselines)

    def test_the_inventory_cannot_be_reused_from_the_source_branch(self):
        self.report(inventories=[dict(self.inventory, head="source")])
        with self.assertRaisesRegex(ValueError, "tested revision"):
            check.verify(self.path, "merge", self.baselines)

    def test_methods_need_distinct_names_until_the_report_can_disambiguate_overloads(self):
        for names in ([], [""], "SaveAsync", ["SaveAsync", "SaveAsync"], [["NotAString"]]):
            with self.subTest(names=names), self.assertRaisesRegex(ValueError, "distinct"):
                self.report(inventories=[dict(self.inventory, operations=names)])
                check.verify(self.path, "merge", self.baselines)

    def test_a_retried_case_does_not_count_as_another_test(self):
        for key in ("testId", "executionId"):
            tree = self.report()
            results = tree.findall("t:Results/t:UnitTestResult", NS)
            results[4].set(key, results[0].get(key))
            tree.write(self.path)
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "distinct|execution"):
                check.verify(self.path, "merge", self.baselines)


if __name__ == "__main__":
    unittest.main()
