"""Guards for the artifact-only Core pair producer and the Docker Images job that calls it (#6619)."""

from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[2]
WORKFLOWS = ROOT / ".github/workflows"
PINNED_ACTION = re.compile(r"[A-Za-z0-9_.-]+/[A-Za-z0-9_./-]+@[0-9a-f]{40}\Z")


def blocks(text, header, indent):
    """Map each key at INDENT under the top-level HEADER to its lines."""
    lines = text.splitlines()
    start = lines.index(f"{header}:") + 1
    found, current = {}, None
    for line in lines[start:]:
        if line and not line.startswith(" ") and not line.startswith("#"):
            break
        key = re.fullmatch(rf"{' ' * indent}([A-Za-z0-9_-]+):.*", line)
        if key:
            current = key.group(1)
            found[current] = []
        if current:
            found[current].append(line)
    return {key: "\n".join(value).rstrip() for key, value in found.items()}


class CorePairWorkflowTests(unittest.TestCase):
    producer = (WORKFLOWS / "core-pair-producer.yml").read_text(encoding="utf-8")
    docker = (WORKFLOWS / "docker.yml").read_text(encoding="utf-8")

    def code(self, text):
        """Workflow text without comment lines, which may name what the workflow never does."""
        return "\n".join(line for line in text.splitlines() if not line.lstrip().startswith("#"))

    def test_producer_is_only_called_and_reads_only(self):
        self.assertEqual(list(blocks(self.producer, "on", 2)), ["workflow_call"])
        self.assertEqual(blocks(self.producer, "permissions", 2),
                         {"contents": "  contents: read", "actions": "  actions: read"})
        code = self.code(self.producer)
        self.assertNotRegex(code, r":\s*write\b")
        for job, body in blocks(self.producer, "jobs", 2).items():
            self.assertNotIn("\n    permissions:", body, job)

    def test_producer_never_reads_secrets_or_pushes(self):
        code = self.code(self.producer)
        self.assertNotIn("secrets.", code)
        for forbidden in ("docker login", "docker push", "--push", "push=true", "push: true", "imagetools create",
                          "type=registry", "type=image", "docker/login-action", "docker/build-push-action"):
            self.assertNotIn(forbidden, code, forbidden)
        # The only Buildx outputs are OCI archives on disk and the resolver image loaded into the runner's daemon.
        self.assertEqual(sorted(set(re.findall(r"--output \"(type=[a-z]+)", code))), ["type=oci"])
        self.assertEqual(code.count("--load"), 1)
        self.assertIn("--load -t core-pair-resolver:local", code)

    def test_producer_pins_actions_and_drops_checkout_credentials(self):
        uses = re.findall(r"uses: (\S+)", self.code(self.producer))
        self.assertTrue(uses)
        for action in uses:
            self.assertRegex(action, PINNED_ACTION)
        checkouts = re.findall(r"uses: actions/checkout@\S+[^\n]*\n((?:\s{8,}.*\n)+)", self.producer)
        self.assertEqual(len(checkouts), self.producer.count("uses: actions/checkout@"))
        for settings in checkouts:
            self.assertIn("persist-credentials: false", settings)

    def test_producer_builds_on_native_runners_from_one_commit(self):
        jobs = blocks(self.producer, "jobs", 2)
        self.assertEqual(list(jobs), ["source", "foundations", "package-run", "core", "pair"])
        for job in ("foundations", "core"):
            self.assertIn("runs-on: ${{ matrix.runner }}", jobs[job])
            self.assertIn("runner: ubuntu-24.04\n", jobs[job])
            self.assertIn("runner: ubuntu-24.04-arm\n", jobs[job])
            self.assertIn('test "$(uname -m)" = "$MACHINE"', jobs[job])
        for job in ("foundations", "package-run", "core", "pair"):
            self.assertIn("ref: ${{ needs.source.outputs.commit }}", jobs[job])
        select = jobs["source"]
        for guard in ('"$GITHUB_REF" != refs/heads/main', "compare/$REQUESTED_COMMIT...$GITHUB_SHA",
                      'if [[ "$EXCLUSIVE" != true ]]', "resolve-packages-run"):
            self.assertIn(guard, select)
        self.assertIn("--foundation-layouts", jobs["core"])
        self.assertIn("docker buildx bake --builder core-pair -f bake.json", jobs["core"])

    def test_docker_images_calls_the_producer_without_secrets(self):
        jobs = blocks(self.docker, "jobs", 2)
        job = jobs["core-pair"]
        self.assertIn("uses: ./.github/workflows/core-pair-producer.yml", job)
        self.assertIn("if: github.event_name == 'workflow_dispatch' && inputs.produce_core_pair", job)
        self.assertNotIn("secrets", self.code(job))
        self.assertIn("    permissions:\n      contents: read\n      actions: read\n    with:", job)
        self.assertNotIn("needs:", job)
        callers = [name for name, body in jobs.items() if "core-pair-producer.yml" in body]
        self.assertEqual(callers, ["core-pair"])

    def test_produce_core_pair_skips_admission_and_every_push(self):
        inputs = blocks(self.docker, "on", 2)["workflow_dispatch"]
        self.assertRegex(inputs, r"produce_core_pair:\n(?:\s{8}.*\n)*?\s{8}type: boolean\n\s{8}default: false")
        admission = blocks(self.docker, "jobs", 2)["admission"]
        self.assertIn("if: github.event_name != 'workflow_dispatch' || "
                      "!(inputs.image_builder_essentials || inputs.produce_core_pair)", admission)
        concurrency = blocks(self.docker, "concurrency", 2)["group"]
        self.assertIn("inputs.produce_core_pair", concurrency)


if __name__ == "__main__":
    unittest.main()
