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

    def test_a_permitted_package_cannot_bundle_a_forbidden_runtime_assembly(self):
        for kind, asset_type, asset in (
            ("runtime", "runtime", "lib/net10.0/CShells.Abstractions.dll"),
            ("runtimeTargets", "runtime", "runtimes/linux-x64/lib/net10.0/Npgsql.dll"),
            ("runtimeTargets", "native", "runtimes/linux-x64/native/libe_sqlite3.so"),
            ("native", "native", "runtimes/osx-arm64/native/libe_sqlite3.dylib"),
        ):
            with self.subTest(kind=kind, asset=asset):
                target = {
                    f"{CORE}/1": {"dependencies": {"Elsa.Serialization.Core": "1"}},
                    "Elsa.Serialization.Core/1": {kind: {asset: {"assetType": asset_type}}},
                }
                with self.assertRaises(RuntimeError) as failure:
                    core_closure(target, "Published")
                self.assertIn(f"Consumer -> {CORE} -> Elsa.Serialization.Core -> {asset}", str(failure.exception))

    def test_a_missing_transitive_package_cannot_produce_a_clean_report(self):
        target = {f"{CORE}/1": {"dependencies": {"Elsa.Serialization.Core": "1"}}}
        with self.assertRaisesRegex(RuntimeError, "Missing dependency"):
            core_closure(target, "Restored")


if __name__ == "__main__":
    unittest.main()
