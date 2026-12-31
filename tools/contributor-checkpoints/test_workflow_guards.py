"""Tests of the release guard that Packages runs, and of who may publish packages."""

import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
from textwrap import dedent
import unittest

import workflow_guards as guards


SCRIPT = Path(guards.__file__)
SHA = "a" * 40


def run_helper(command: str, env: dict[str, str]) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [sys.executable, str(SCRIPT), command],
        env=os.environ | env,
        capture_output=True,
        text=True,
        check=False,
    )


class WorkflowGuardTests(unittest.TestCase):
    def test_release_matrix_and_event_text_as_data(self) -> None:
        cases = (
            ("prereleased", "true", "contributor-preview-2026-10-07.1", True),
            ("published", "true", "contributor-preview-2026-10-07.2", True),
            ("published", "true", "v4.0.0-preview", False),
            ("published", "false", "contributor-preview-2026-10-07.1", False),
            ("prereleased", "true", "contributor-preview-2026-10-07.0", False),
            ("prereleased", "true", "contributor-preview-2026-10-07.01", False),
            ("prereleased", "true", "contributor-preview-2026-99-07.1", False),
            ("released", "true", "contributor-preview-2026-10-07.1", False),
            ("", "true", "contributor-preview-2026-10-07.1", False),
        )
        for action, prerelease, tag, expected in cases:
            with self.subTest(action=action, prerelease=prerelease, tag=tag):
                self.assertEqual(expected, guards.is_metadata_only_checkpoint(action, prerelease, tag))

        with tempfile.TemporaryDirectory() as temporary:
            marker = Path(temporary) / "unexpected"
            refused = run_helper("release", {
                "RELEASE_ACTION": "published",
                "RELEASE_PRERELEASE": "true",
                "RELEASE_TAG_NAME": f"$(touch {marker})",
            })
            accepted = run_helper("release", {
                "RELEASE_ACTION": "published",
                "RELEASE_PRERELEASE": "true",
                "RELEASE_TAG_NAME": "contributor-preview-2026-10-07.1",
            })
            ordinary = run_helper("release", {
                "RELEASE_ACTION": "published",
                "RELEASE_PRERELEASE": "false",
                "RELEASE_TAG_NAME": "v4.0.0",
            })
            self.assertEqual(1, refused.returncode)
            self.assertFalse(marker.exists())
            self.assertEqual(0, accepted.returncode)
            self.assertEqual(1, ordinary.returncode)
            self.assertIn("Packages from a GitHub Release are not published", ordinary.stdout)
            self.assertIn("#2085", ordinary.stdout)

    def test_a_push_does_not_start_studio_packages(self) -> None:
        packages = (SCRIPT.parents[2] / ".github/workflows/studio-packages.yml").read_text()
        self.assertNotIn("\n  push:", packages.split("env:", 1)[0])

    def test_studio_versions_by_ref_and_publish_target(self) -> None:
        workflow = (SCRIPT.parents[2] / ".github/workflows/studio-packages.yml").read_text()
        step = workflow.split("\n        id: version\n", 1)[1].split("\n      - ", 1)[0]
        script = "git() { :; }\n" + dedent(step.split("        run: |\n", 1)[1])
        cases = (
            ("none", "false", "branch", "main", "", "4.0.0-preview.17"),
            ("none", "false", "branch", "feat/some_fix", "", "4.0.0-some-fix.17"),
            ("none", "false", "branch", "release/4.0", "", "4.0.0"),
            ("none", "false", "branch", "preview-fix/4001.1", "", "4.0.0-preview.4001.1"),
            ("none", "false", "branch", "preview-fix/4001", "", None),
            ("feedz-preview", "true", "branch", "main", "4.0.0-preview.18", "4.0.0-preview.18"),
            ("feedz-preview", "false", "branch", "main", "4.0.0-preview.18", None),
            ("feedz-preview", "true", "branch", "release/4.0", "4.0.0-preview.18", None),
            ("feedz-preview", "true", "branch", "preview-fix/4001.1", "", "4.0.0-preview.4001.1"),
            ("feedz-preview", "true", "branch", "feat/some_fix", "", None),
        )
        for target, enabled, ref_type, ref_name, preview, version in cases:
            with self.subTest(target=target, enabled=enabled, ref=ref_name), tempfile.TemporaryDirectory() as directory:
                output = Path(directory) / "output"
                result = subprocess.run(["bash", "-c", script], env=os.environ | {
                    "PUBLISH_TARGET": target,
                    "PUBLISHING_ENABLED": enabled,
                    "PREVIEW_VERSION": preview,
                    "GITHUB_REF_TYPE": ref_type,
                    "GITHUB_REF_NAME": ref_name,
                    "GITHUB_SHA": SHA,
                    "GITHUB_RUN_NUMBER": "17",
                    "GITHUB_OUTPUT": str(output),
                    "GITHUB_STEP_SUMMARY": os.devnull,
                    "base_version": "4.0.0",
                }, capture_output=True, text=True, check=False)
                if version is None:
                    self.assertEqual(1, result.returncode, result.stdout + result.stderr)
                    self.assertFalse(output.exists())
                else:
                    self.assertEqual(0, result.returncode, result.stdout + result.stderr)
                    self.assertIn(f"version={version}\n", output.read_text())

    def test_a_preview_fix_must_start_at_its_preview(self) -> None:
        repo = SCRIPT.parents[2]
        for workflow, first_use in (("packages.yml", "id: plan"), ("studio-packages.yml", "id: version")):
            text = (repo / ".github/workflows" / workflow).read_text()
            self.assertLess(text.index("tools/versioning/require-preview-start.sh"), text.index(first_use), workflow)

        with tempfile.TemporaryDirectory() as directory:
            for name, output in (
                ("docker", json.dumps({"linux/amd64": {"config": {"Labels": {"org.opencontainers.image.revision": "a" * 40}}}})),
                ("git", "$START"),
            ):
                command = Path(directory) / name
                command.write_text(f"#!/bin/sh\ncat <<END\n{output}\nEND\n")
                command.chmod(0o755)
            for start, code in (("a" * 40, 0), ("b" * 40, 1)):
                result = subprocess.run(["bash", str(repo / "tools/versioning/require-preview-start.sh")], env=os.environ | {
                    "PATH": f"{directory}:{os.environ['PATH']}", "GITHUB_REF_NAME": "preview-fix/4001.1", "START": start,
                }, capture_output=True, text=True, check=False)
                self.assertEqual(code, result.returncode, result.stdout + result.stderr)

    def test_packages_nightly_validates_but_writers_require_manual_inputs(self) -> None:
        workflow = (SCRIPT.parents[2] / ".github/workflows/packages.yml").read_text()
        self.assertNotIn("\n  push:", workflow.split("\njobs:\n", 1)[0])
        self.assertRegex(workflow, r"(?m)^      publish:\n(?:        .+\n)*?        type: boolean\n        default: false$")
        pack = workflow.split("\n  pack:\n", 1)[1].split("\n  attest:\n", 1)[0]
        self.assertIn("actions/upload-artifact@", pack)
        self.assertIn("name: elsa-foundation-nuget-packages", pack)

        guard = (
            "${{ github.repository == 'elsa-workflows/elsa-foundation' && github.event_name == 'workflow_dispatch' "
            "&& ((inputs.publish == true && needs.pack.outputs.mode == 'preview-fix') || (github.ref == 'refs/heads/main' "
            "&& ((inputs.publish == true && needs.pack.outputs.mode == 'publish') "
            "|| (inputs.bootstrap == true && needs.pack.outputs.mode == 'bootstrap')))) "
            "&& needs.pack.outputs.affected != '0' }}"
        )
        # A release candidate is attested too, and published by the Release workflow.
        attest_guard = (
            "${{ github.repository == 'elsa-workflows/elsa-foundation' && github.event_name == 'workflow_dispatch' "
            "&& (needs.pack.outputs.mode == 'candidate' "
            "|| (inputs.publish == true && needs.pack.outputs.mode == 'preview-fix') || (github.ref == 'refs/heads/main' "
            "&& ((inputs.publish == true && needs.pack.outputs.mode == 'publish') "
            "|| (inputs.bootstrap == true && needs.pack.outputs.mode == 'bootstrap')))) "
            "&& needs.pack.outputs.affected != '0' }}"
        )
        for job, expected in (("attest", attest_guard), ("publish", guard)):
            with self.subTest(job=job):
                body = workflow.split(f"\n  {job}:\n", 1)[1]
                condition = body.split("\n    if: >-\n", 1)[1].split("\n    runs-on:", 1)[0]
                self.assertEqual(expected, " ".join(condition.split()))

        queue = workflow.split("\nconcurrency:\n  group: >-\n", 1)[1].split("\n  cancel-in-progress:", 1)[0]
        self.assertEqual(
            "${{ github.repository == 'elsa-workflows/elsa-foundation' && github.ref == 'refs/heads/main' "
            "&& github.event_name == 'workflow_dispatch' && (inputs.publish == true || inputs.bootstrap == true) "
            "&& 'publish-state' || format('packages-{0}', github.run_id) }}",
            " ".join(queue.split()),
        )

    def test_packages_runs_the_release_guard(self) -> None:
        repo = SCRIPT.parents[2]
        packages = (repo / ".github/workflows/packages.yml").read_text()
        ci = (repo / ".github/workflows/ci.yml").read_text()
        self.assertIn("run: python3 tools/contributor-checkpoints/workflow_guards.py release", packages)
        self.assertIn("RELEASE_TAG_NAME: ${{ github.event.release.tag_name }}", packages)
        self.assertIn("if: ${{ github.event_name != 'release' }}", packages)
        self.assertIn("python3 tools/contributor-checkpoints/test_workflow_guards.py", ci)


if __name__ == "__main__":
    unittest.main()
