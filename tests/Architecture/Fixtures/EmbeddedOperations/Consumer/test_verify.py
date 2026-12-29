import unittest

from verify import CONTAINER, CORE, core_closure


class InstalledPackageTests(unittest.TestCase):
    def test_a_container_supplied_by_the_consumer_is_distinct_from_the_same_package_reached_by_core(self):
        target = {
            "Consumer/1": {"dependencies": {CORE: "1", CONTAINER: "1"}},
            f"{CORE}/1": {"dependencies": {"Elsa.Serialization.Core": "1"}},
            "Elsa.Serialization.Core/1": {},
            f"{CONTAINER}/1": {},
        }
        self.assertEqual({f"{CORE}/1", "Elsa.Serialization.Core/1"}, core_closure(target, "Published"))
        for added in (CONTAINER, "Npgsql", "Microsoft.Data.Sqlite", "CShells.Abstractions"):
            with self.subTest(package=added):
                changed = {**target, f"{added}/1": {}, "Elsa.Serialization.Core/1": {"dependencies": {added: "1"}}}
                with self.assertRaises(RuntimeError) as failure:
                    core_closure(changed, "Published")
                self.assertIn(f"Consumer -> {CORE} -> Elsa.Serialization.Core -> {added}", str(failure.exception))

    def test_a_missing_transitive_package_cannot_produce_a_clean_report(self):
        target = {f"{CORE}/1": {"dependencies": {"Elsa.Serialization.Core": "1"}}}
        with self.assertRaisesRegex(RuntimeError, "Missing dependency"):
            core_closure(target, "Restored")


if __name__ == "__main__":
    unittest.main()
