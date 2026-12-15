"""Exercise the candidate reader through the existing signature verifier with synthetic predicates."""
from contextlib import redirect_stderr, redirect_stdout
from io import StringIO
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch
import zipfile

from collect import FINGERPRINT_ENTRY, sha256
import verify
from verify_retained_candidate import main, verify_retained


CANDIDATE = "a" * 40
LEDGER = "b" * 40
ORIGINAL = "c" * 40
FINGERPRINT = "sha256:" + "d" * 64
RUN = "123"
ATTEMPT = "2"


class RetainedCandidateTests(unittest.TestCase):
    def setUp(self):
        scratch = TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.directory = self.root / "retained"
        self.directory.mkdir()
        self.plan = self.root / "plan.json"
        self.receipt = self.root / "subjects.json"
        self.reused = self.row("Elsa.Reused", "4.0.40", requires_build=False)
        self.new = self.row("Elsa.New", "4.1.0", requires_build=True)
        self.write_plan(self.reused, self.new)
        self.file = self.package(self.reused)
        self.original_bytes = self.file.read_bytes()
        self.signed_digests = {("Elsa.Reused", "4.0.40"): sha256(self.original_bytes)}
        self.producer_source = ORIGINAL
        self.invocation_run = RUN
        self.invocation_attempt = ATTEMPT
        self.provenance_available = True
        self.inventory_available = True
        self.producer_properties = []
        self.on_read = None
        self.captures = []
        gh = patch.object(verify.subprocess, "check_output", side_effect=self.predicates)
        self.addCleanup(gh.stop)
        self.gh = gh.start()

    def row(self, package_id, version, *, requires_build):
        return {"package_id": package_id, "version": version, "fingerprint": FINGERPRINT,
                "project_path": f"src/{package_id}.csproj", "version_line": "B", "requires_build": requires_build}

    def write_plan(self, *rows):
        ids = [row["package_id"] for row in rows]
        self.plan.write_text(json.dumps({"schema_version": 1, "kind": "ga-candidate",
            "pins": {"source_commit": CANDIDATE, "publish_state_revision": LEDGER, "dependency_map_sha256": "a" * 64},
            "approved_package_ids": ids, "first_party_package_ids": ids, "packages": rows,
            "build_projects": [row["project_path"] for row in rows if row["requires_build"]]}), encoding="utf-8")

    def package(self, row, *, original_source=ORIGINAL, payload="original payload", filename=None):
        path = self.directory / (filename or f"{row['package_id']}.{row['version']}.nupkg")
        with zipfile.ZipFile(path, "w") as archive:
            archive.writestr("Package.nuspec", f"<package><metadata><id>{row['package_id']}</id>"
                             f"<version>{row['version']}</version><repository commit='{original_source}'/>"
                             "</metadata></package>")
            archive.writestr(FINGERPRINT_ENTRY, json.dumps({"schema_version": 1, "fingerprint": row["fingerprint"]}))
            archive.writestr("lib/net10.0/Fixture.dll", payload)
        return path

    def subject(self, row, path):
        return {"id": row["package_id"], "version": row["version"], "name": path.name,
                "sha256": sha256(path.read_bytes()), "sbom_sha256": "a" * 64}

    def write_receipt(self, *subjects, path=None):
        receipt = path or self.receipt
        receipt.write_text(json.dumps(subjects), encoding="utf-8")
        return receipt, sha256(receipt.read_bytes())

    def retained_receipt(self):
        return self.write_receipt(self.subject(self.reused, self.file))

    def predicates(self, command, **_):
        if command == ["gh", "--version"]:
            return "gh version 2.103.2 (2026-10-23)\n"

        def invocation(run, attempt):
            return f"https://github.com/{verify.REPO}/actions/runs/{run}/attempts/{attempt}"

        self.assertEqual(["gh", "attestation", "verify"], command[:3])
        captured = Path(command[3])
        self.assertNotEqual(self.directory, captured.parent)
        self.captures.append(captured)
        package, version, source = verify.identity(captured)
        for flag, expected in (("--repo", verify.REPO), ("--signer-workflow", verify.WORKFLOW),
                               ("--source-ref", "refs/heads/main"), ("--source-digest", source)):
            self.assertEqual(expected, command[command.index(flag) + 1])
        self.assertNotIn(CANDIDATE, command)
        self.assertNotIn(LEDGER, command)
        if self.on_read:
            self.on_read(captured)

        original_invocation = invocation(RUN, ATTEMPT)
        if "https://slsa.dev/provenance/v1" in command:
            if not self.provenance_available:
                return "[]"
            predicate = {"runDetails": {"metadata": {"invocationId": invocation(self.invocation_run,
                                                                                 self.invocation_attempt)}}}
        else:
            self.assertIn("https://cyclonedx.org/bom", command)
            if not self.inventory_available:
                return "[]"
            predicate = {"bomFormat": "CycloneDX", "specVersion": "1.6", "metadata": {
                "component": {"name": package, "version": version, "hashes": [
                    {"alg": "SHA-256", "content": self.signed_digests[(package, version)]}]},
                "properties": [{"name": "elsa:commit", "value": self.producer_source},
                               {"name": "elsa:producer-run", "value": RUN},
                               {"name": "elsa:producer-attempt", "value": ATTEMPT}, *self.producer_properties]}}
        return json.dumps([{"verificationResult": {"statement": {"predicate": predicate},
                            "signature": {"certificate": {"runInvocationURI": original_invocation}}}}])

    def test_selected_retained_set_authenticates_the_original_source_run_and_attempt(self):
        subject = self.subject(self.reused, self.file)
        subject.update(producer_run="99", producer_attempt="99", producer_source_commit=LEDGER)
        prior_preview = {"id": "Elsa.Unrelated", "version": "4.0.1-preview", "name": "Elsa.Unrelated.4.0.1-preview.nupkg",
                         "sha256": "a" * 64, "sbom_sha256": "a" * 64}
        receipt = self.write_receipt(subject, prior_preview)

        result = verify_retained(self.plan, self.directory, [receipt])

        self.assertEqual(CANDIDATE, result["source_commit"])
        self.assertEqual(sha256(self.plan.read_bytes()), result["candidate_plan_sha256"])
        self.assertEqual([{"package_id": "Elsa.Reused", "version": "4.0.40", "name": self.file.name,
                           "sha256": subject["sha256"], "subject_manifest_sha256": receipt[1],
                           "producer_source_commit": ORIGINAL, "producer_run": RUN, "producer_attempt": ATTEMPT}],
                         result["packages"])
        self.assertEqual(3, self.gh.call_count)
        self.assertFalse(any(path.exists() for path in self.captures))

    def test_each_retained_package_can_use_a_distinct_pinned_manifest(self):
        second = self.row("Elsa.Another", "4.0.12", requires_build=False)
        self.write_plan(self.reused, self.new, second)
        other = self.package(second)
        first = self.retained_receipt()
        subject = self.subject(second, other)
        self.signed_digests[(subject["id"], subject["version"])] = subject["sha256"]
        last = self.write_receipt(subject, path=self.root / "second-subjects.json")

        arguments = ["verify_retained_candidate.py", str(self.plan), str(self.directory),
                     "--subjects", str(first[0]), first[1], "--subjects", str(last[0]), last[1]]
        with patch.object(sys, "argv", arguments), redirect_stdout(StringIO()) as output:
            main()

        result = json.loads(output.getvalue())
        self.assertEqual([last[1], first[1]], [row["subject_manifest_sha256"] for row in result["packages"]])

    def test_no_retained_selection_does_not_read_signatures(self):
        self.write_plan(self.new)
        self.file.unlink()
        self.assertEqual([], verify_retained(self.plan, self.directory, [])["packages"])
        self.gh.assert_not_called()

    def test_missing_or_ambiguous_pinned_subject_is_refused_without_lookup(self):
        receipt = self.retained_receipt()
        no_match = self.write_receipt(self.subject({**self.reused, "version": "4.0.41"},
                                     self.package({**self.reused, "version": "4.0.41"})), path=self.root / "previous.json")
        for receipts, reason in (([], "Missing pinned"), ([no_match], "Missing pinned"),
                                 ([receipt, receipt], "More than one pinned manifest")):
            with self.subTest(reason=reason), self.assertRaisesRegex(ValueError, reason):
                verify_retained(self.plan, self.directory, receipts)
        self.gh.assert_not_called()

    def test_tampered_subject_manifest_and_missing_manifest_file_are_refused(self):
        receipt, pinned = self.retained_receipt()
        receipt.write_bytes(receipt.read_bytes() + b"\n")
        with self.assertRaisesRegex(ValueError, "pinned subject manifest digest"):
            verify_retained(self.plan, self.directory, [(receipt, pinned)])
        receipt.unlink()
        with self.assertRaises(FileNotFoundError):
            verify_retained(self.plan, self.directory, [(receipt, pinned)])
        self.gh.assert_not_called()

    def test_retained_directory_excludes_new_builds_and_requires_all_reused_files(self):
        receipt = self.retained_receipt()
        new_file = self.package(self.new)
        with self.assertRaisesRegex(ValueError, r"unexpected: .*Elsa.New"):
            verify_retained(self.plan, self.directory, [receipt])
        new_file.unlink()
        self.file.unlink()
        with self.assertRaisesRegex(ValueError, r"missing: .*Elsa.Reused"):
            verify_retained(self.plan, self.directory, [receipt])
        self.gh.assert_not_called()

    def test_same_fingerprint_with_different_archive_bytes_is_refused(self):
        receipt = self.retained_receipt()
        self.package(self.reused, payload="rebuilt payload with the same fingerprint")
        with self.assertRaisesRegex(ValueError, "original subject archive bytes"):
            verify_retained(self.plan, self.directory, [receipt])
        self.gh.assert_not_called()

    def test_pinning_new_archive_bytes_does_not_make_an_older_signature_apply(self):
        self.package(self.reused, payload="rebuilt and sealed with a new manifest")
        with self.assertRaisesRegex(ValueError, "expected package inventory"):
            verify_retained(self.plan, self.directory, [self.retained_receipt()])

    def test_preview_identity_and_wrong_fingerprint_are_refused_even_when_subject_bytes_match(self):
        for replacements, reason in (({"version": "4.0.40-preview"}, "planned retained stable identity"),
                                     ({"package_id": "Elsa.Other"}, "planned retained stable identity"),
                                     ({"fingerprint": "sha256:" + "f" * 64}, "planned input fingerprint")):
            with self.subTest(reason=reason):
                self.package({**self.reused, **replacements}, filename=self.file.name)
                with self.assertRaisesRegex(ValueError, reason):
                    verify_retained(self.plan, self.directory, [self.retained_receipt()])
        self.gh.assert_not_called()

    def test_original_provenance_and_signed_inventory_are_both_required(self):
        receipt = self.retained_receipt()
        for field in ("provenance_available", "inventory_available"):
            with self.subTest(field=field), patch.object(self, field, False):
                with self.assertRaises(verify.NoAttestations):
                    verify_retained(self.plan, self.directory, [receipt])
        for field, value in (("producer_source", LEDGER), ("invocation_run", "999"), ("invocation_attempt", "1")):
            with self.subTest(field=field), patch.object(self, field, value):
                with self.assertRaisesRegex(ValueError, "expected package inventory"):
                    verify_retained(self.plan, self.directory, [receipt])

    def test_ambiguous_authenticated_run_property_is_refused(self):
        self.producer_properties = [{"name": "elsa:producer-run", "value": RUN}]
        with self.assertRaisesRegex(ValueError, "ambiguous signed producer property"):
            verify_retained(self.plan, self.directory, [self.retained_receipt()])

    def test_original_path_replacement_does_not_change_the_bytes_seen_by_the_signature_reader(self):
        receipt = self.retained_receipt()

        def replace_path(captured):
            self.file.write_bytes(b"not the captured package")
            self.assertEqual(self.original_bytes, captured.read_bytes())

        self.on_read = replace_path
        result = verify_retained(self.plan, self.directory, [receipt])
        self.assertEqual(sha256(self.original_bytes), result["packages"][0]["sha256"])
        self.assertNotEqual(self.original_bytes, self.file.read_bytes())
        self.assertFalse(any(path.exists() for path in self.captures))

    def test_cli_emits_no_success_output_without_original_verification(self):
        receipt, pinned = self.retained_receipt()
        self.invocation_attempt = "1"
        arguments = ["verify_retained_candidate.py", str(self.plan), str(self.directory), "--subjects", str(receipt), pinned]
        with patch.object(sys, "argv", arguments), redirect_stdout(StringIO()) as output, redirect_stderr(StringIO()) as error:
            with self.assertRaises(SystemExit) as result:
                main()
        self.assertEqual(1, result.exception.code)
        self.assertEqual("", output.getvalue())
        self.assertIn("expected package inventory", error.getvalue())


if __name__ == "__main__":
    unittest.main()
