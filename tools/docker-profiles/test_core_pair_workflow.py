"""Guards for the artifact-only Core pair producer and the Docker Images job that calls it (#6619)."""

import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import textwrap
import unittest

ROOT = Path(__file__).resolve().parents[2]
WORKFLOWS = ROOT / ".github/workflows"
PINNED_ACTION = re.compile(r"[A-Za-z0-9_.-]+/[A-Za-z0-9_./-]+@[0-9a-f]{40}\Z")
TOOLS = ROOT / "tools/docker-profiles"
TOOL = re.compile(r"((?:tools/docker-profiles|studio/docker/profiles/essentials)/\w+\.py)")
SERVER_SMOKE = "tools/docker-profiles/smoke.py"
STUDIO_SMOKE = "studio/docker/profiles/essentials/smoke.py"


def local_imports(path):
    """PATH and the tools/docker-profiles modules it imports, directly or through another of them."""
    found, pending = set(), [path]
    while pending:
        current = pending.pop()
        if current in found:
            continue
        found.add(current)
        text = (ROOT / current).read_text(encoding="utf-8")
        for name in re.findall(r"^ *(?:from|import) (\w+)", text, re.MULTILINE):
            if (TOOLS / f"{name}.py").is_file():
                pending.append(f"tools/docker-profiles/{name}.py")
    return found


def steps(job):
    """Map each step name in JOB to its lines."""
    found = {}
    for step in re.split(r"\n      - ", job)[1:]:
        name = re.match(r"(?:name: (.+)|uses: (\S+))", step)
        found[name.group(1) or name.group(2)] = step
    return found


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
        # One digest per .NET base for both architectures' Foundations and the Server builder.
        self.assertEqual(self.producer.count("docker buildx imagetools inspect"), 1)
        self.assertIn('docker buildx imagetools inspect "mcr.microsoft.com/dotnet/$image:10.0"', select)
        for image, variable in (("sdk", "SDK_IMAGE"), ("aspnet", "ASPNET_IMAGE")):
            self.assertIn(f'--build-context "mcr.microsoft.com/dotnet/{image}:10.0=docker-image://${variable}"',
                          jobs["foundations"])
            self.assertIn(f"{variable}: ${{{{ needs.source.outputs.{image}_image }}}}", jobs["foundations"])
            self.assertIn(f"{variable}: ${{{{ needs.source.outputs.{image}_image }}}}", jobs["package-run"])
        self.assertIn("uses a base image the Core pair producer does not pin", jobs["foundations"])
        self.assertIn('--server-builder-sdk "$SDK_IMAGE"', jobs["package-run"])
        self.assertIn('--foundation-runtime-base "$ASPNET_IMAGE"', jobs["package-run"])
        # Bake reads the Foundation layouts outside the plan directory only with this grant.
        self.assertIn('docker buildx bake --builder core-pair --allow "fs.read=$run/foundations" -f payload.json',
                      jobs["core"])

    def test_only_the_replayed_stock_pair_can_reach_intake(self):
        jobs = blocks(self.producer, "jobs", 2)
        core = jobs["core"]
        order = ["dotnet tool restore --configfile NuGet.config", "rivetline_core.py prepare",
                 "-f payload.json", "rivetline_core.py build", "core_pair.py inventory",
                 "rivetline-evidence", "--variant core --verify-core-resume", "core_pair_signin.py",
                 "actions/upload-artifact"]
        self.assertEqual([core.index(token) for token in order], sorted(core.index(token) for token in order))
        self.assertNotIn("-f bake.json", core)
        pair = jobs["pair"]
        self.assertLess(pair.index("core_pair.py pair"), pair.index("rivetline_core.py verify-pair"))
        self.assertLess(pair.index("rivetline_core.py verify-pair"), pair.index("actions/upload-artifact"))

    def test_producer_tools_come_from_the_same_files_as_the_workflow(self):
        jobs = blocks(self.producer, "jobs", 2)
        checked = set(TOOL.findall(jobs["source"]))
        invoked = set(re.findall(rf"(?:python3 |/src/){TOOL.pattern}", self.producer))
        self.assertEqual(invoked, {SERVER_SMOKE, STUDIO_SMOKE} | {
            f"tools/docker-profiles/{name}.py" for name in
            ("oci_layout", "core_package_run", "plan_core_pair", "core_pair", "core_pair_signin", "rivetline_core")})
        imported = set().union(*(local_imports(path) for path in invoked))
        self.assertIn("tools/docker-profiles/profile_acceptance.py", imported)
        self.assertEqual(imported, checked)
        self.assertIn(".github/workflows/core-pair-producer.yml", jobs["source"])
        self.assertIn('contents/$path?ref=$REQUESTED_COMMIT', jobs["source"])
        for path in ("tools/docker-profiles/rivetline/.config/dotnet-tools.json",
                     "tools/docker-profiles/rivetline/NuGet.config",
                     "tools/contributor-pair-proof/core-signin.mjs",
                     "tools/contributor-pair-proof/package.json",
                     "tools/contributor-pair-proof/package-lock.json"):
            self.assertIn(path, jobs["source"])

    def test_exact_packages_artifact_is_resolver_input_and_manifest_provenance(self):
        jobs = blocks(self.producer, "jobs", 2)
        source = jobs["source"]
        package = jobs["package-run"]
        self.assertIn(".workflow_run.id == $run and .workflow_run.head_sha == $sha", source)
        self.assertIn("Expected one current Packages artifact", source)
        self.assertIn("artifact-ids: ${{ steps.select.outputs.packages_artifact_id }}", source)
        for field in ("id", "sha256"):
            self.assertIn(f"${{{{ needs.source.outputs.packages_artifact_{field} }}}}", package)
        self.assertIn('actions/artifacts/$PACKAGES_ARTIFACT_ID/zip', package)
        self.assertIn('target=/input/packages.zip,readonly"', package)
        self.assertIn('--packages-archive /input/packages.zip --packages-archive-sha256 "$PACKAGES_ARTIFACT_SHA256"',
                      package)
        self.assertIn('--source-sha "$COMMIT" --output /out/server', package)
        self.assertIn('--server-versions-artifact-id "$PACKAGES_ARTIFACT_ID"', package)
        self.assertIn('--server-versions-artifact-sha256 "$PACKAGES_ARTIFACT_SHA256"', package)

    def test_core_job_smokes_both_loaded_images_offline_before_upload(self):
        core = blocks(self.producer, "jobs", 2)["core"]
        names = list(steps(core))
        smoke = names.index("Smoke both Core images offline")
        self.assertEqual(names[smoke - 1], "Install locked Playwright harness for paired sign-in")
        self.assertEqual(names[smoke - 3], "Plan and build both Core images offline")
        self.assertTrue(names[smoke + 1].startswith("actions/upload-artifact@"))
        step = steps(core)["Smoke both Core images offline"]
        code = self.code(step)
        # The archives load into the runner's own daemon; nothing is pulled, tagged for a registry or pushed.
        # The classic store needs the Docker manifest.json; the loadable copy lives outside the uploaded build.
        self.assertIn('oci_layout.py loadable --tag "core-$product:smoke" \\\n'
                      '              "$build/$product.oci.tar" "$RUNNER_TEMP/core-load/$product.tar"', code)
        self.assertIn('docker load -i "$RUNNER_TEMP/core-load/$product.tar"', code)
        self.assertNotIn('docker load -i "$build/', code)
        # The smokes test the inventoried image, found by the digests inventory.json records.
        self.assertIn(".images[$product] | .manifest, .config' \"$build/inventory.json\"", code)
        for forbidden in ("docker pull", "docker tag", "docker push", "--network host", "secrets."):
            self.assertNotIn(forbidden, code, forbidden)
        self.assertIn(f'python3 {SERVER_SMOKE} "${{images[server]}}" --variant core', code)
        self.assertIn('> "$build/smoke/server.json"', code)
        self.assertIn(f'python3 {STUDIO_SMOKE} "${{images[studio]}}" --profile core', code)
        # The Studio smoke compares the image with the build context plan_core_pair.py prepared for it.
        self.assertIn('--context "$RUNNER_TEMP/plan/studio"', code)
        self.assertIn('cp "$logs/studio/smoke.json" "$build/smoke/studio.json"', code)
        self.assertIn('core_pair_signin.py --inventory "$build/inventory.json"', code)
        self.assertIn('--output "$build/smoke/paired-signin.json"', code)
        self.assertIn('build="$RUNNER_TEMP/core-build"', code)
        self.assertIn('--output "$RUNNER_TEMP/core-build"', steps(core)["Plan and build both Core images offline"])
        self.assertIn('plan="$RUNNER_TEMP/plan"', steps(core)["Plan and build both Core images offline"])
        diagnostics = steps(core)["Retain the build and smoke logs after a failure"]
        self.assertIn("if: failure()", diagnostics)
        self.assertIn("${{ runner.temp }}/core-smoke/", diagnostics)
        self.assertIn("${{ runner.temp }}/core-build/smoke/", diagnostics)
        # pair checks the smoke results and copies them into the checksummed core-pair artifact.
        pair = self.code(blocks(self.producer, "jobs", 2)["pair"])
        self.assertLess(pair.index("core_pair.py pair"), pair.index("> SHA256SUMS"))

    def test_each_attempt_keeps_its_own_artifacts(self):
        names = re.findall(r"name: (core-[a-z0-9-]+-\$\{\{ [^}]+ \}\}(?:-\$\{\{ [^}]+ \}\})?)", self.producer)
        self.assertTrue(names)
        for name in names:
            self.assertTrue(name.endswith("${{ needs.source.outputs.run_key }}")
                            or name.startswith("core-build-diagnostics-"), name)
        self.assertIn('echo "run_key=$GITHUB_RUN_ID.$GITHUB_RUN_ATTEMPT"', self.producer)
        self.assertIn('echo "studio_version=4.0.0-core.$GITHUB_RUN_NUMBER.$GITHUB_RUN_ATTEMPT"', self.producer)
        for artifact in ("core-package-run", "core-pair"):
            upload = re.search(rf"name: {artifact}-\$\{{\{{ needs.source.outputs.run_key \}}\}}\n"
                               r"(?:\s{10}.*\n)+", self.producer + "\n")
            self.assertIn("retention-days: 90", upload.group(0), artifact)
        # Re-running one job of a finished run reuses run_key; its upload must fail, never replace an artifact.
        keyed = re.findall(r"uses: actions/upload-artifact@[^\n]*\n(?:\s+id: \S+\n)?\s+with:\n"
                           r"\s+name: core-[^\n]*\$\{\{ needs.source.outputs.run_key \}\}\n((?:\s{10}.*\n)+)",
                           self.producer + "\n")
        self.assertEqual(len(keyed), 4)
        for settings in keyed:
            self.assertIn("overwrite: false", settings)
        self.assertNotIn("overwrite: true", self.producer)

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
        jobs = blocks(self.docker, "jobs", 2)
        self.assertIn("if: >-\n"
                      "      github.event_name == 'workflow_dispatch' && github.repository == 'elsa-workflows/elsa-foundation' &&\n"
                      "      github.ref == 'refs/heads/main' && !(inputs.image_builder_core || inputs.produce_core_pair)",
                      jobs["admission"])
        self.assertIn("if: github.event_name == 'workflow_dispatch' && inputs.image_builder_core && "
                      "!inputs.produce_core_pair", jobs["image-builder-core"])
        self.assertIn("exclusive: ${{ !(inputs.publish || inputs.build_profiles || "
                      "inputs.publish_profiles || inputs.image_builder_core) }}", jobs["core-pair"])
        check = steps(jobs["image-builder-core"])["Check the requested build"]
        self.assertIn("OTHER_MODES: ${{ inputs.publish || inputs.build_profiles || inputs.publish_profiles }}", check)
        self.assertIn('if [[ "$REQUESTED_COMMIT" != "$GITHUB_SHA" || "$OTHER_MODES" == true ]]; then', check)
        concurrency = blocks(self.docker, "concurrency", 2)["group"]
        self.assertIn("inputs.produce_core_pair", concurrency)

    def test_image_builder_verifies_core(self):
        """Image Builder carries no settings/ directory or add-on feed, so it builds Core, which needs neither."""
        inputs = blocks(self.docker, "on", 2)["workflow_dispatch"]
        self.assertIn("image_builder_core:", inputs)
        jobs = blocks(self.docker, "jobs", 2)
        self.assertNotIn("image-builder-essentials", jobs)
        build = steps(jobs["image-builder-core"])["Build and verify an offline Core image"]
        self.assertIn("local-server-profile.py --profile core --image-builder", build)
        self.assertIn('smoke.py "$ELSA_PROFILE_IMAGE" --variant core', build)
        self.assertNotIn("image_builder_essentials", self.docker)

    def run_profile_selection(self, release):
        step = steps(blocks(self.docker, "jobs", 2)["versions"])["Select the server profile build and publication matrix"]
        script = textwrap.dedent(step.split("        run: |\n", 1)[1])
        with tempfile.TemporaryDirectory() as temporary:
            output = Path(temporary, "output")
            subprocess.run(["bash", "-ec", script], check=True, env=os.environ | {
                "GITHUB_OUTPUT": str(output), "RELEASE_ALL_PROFILES": "true" if release else "false"})
            return dict(line.split("=", 1) for line in output.read_text().splitlines())

    def test_profile_selectors_are_essentials_elsa3_import_and_core(self):
        """Releases build and verify all three recipes and publish essentials and elsa3-import; Core stays an artifact."""
        essentials = {"image": "elsa-server-essentials", "destination": "elsaworkflows/elsa-essentials-host:profile-"}
        main = self.run_profile_selection(release=False)
        self.assertEqual(json.loads(main["profiles"]), ["essentials"])
        self.assertEqual(json.loads(main["stage"]), [essentials])
        release = self.run_profile_selection(release=True)
        self.assertEqual(json.loads(release["profiles"]), ["essentials", "elsa3-import", "core"])
        self.assertEqual(json.loads(release["stage"]), [
            {"image": "elsa-profile-builder", "destination": "elsaworkflows/elsa-foundation-host:builder-"},
            {"image": "elsa-server-elsa3-import", "destination": "elsaworkflows/elsa-foundation-host:elsa3-import-"},
            essentials,
        ])
        for profile in json.loads(release["profiles"]):
            self.assertTrue((ROOT / "docker/profiles" / profile / "Dockerfile").is_file(), profile)

        jobs = blocks(self.docker, "jobs", 2)
        export = steps(jobs["package-profiles"])["Export the tested image and its build inputs"]
        self.assertIn('if [ "$PROFILE" = essentials ]; then', export)
        self.assertIn("RECORD_ESSENTIALS_RECEIPT: ${{ matrix.image == 'elsa-server-essentials' && ", jobs["stage-profile-images"])
        publish = steps(jobs["publish-profile-release"])["Publish Foundation and its builder before exposing profile tags"]
        self.assertIn('essentials="elsaworkflows/elsa-essentials-host:profile-$VERSION"', publish)
        self.assertIn('if [ "$target" = "$FOUNDATION:essentials-$VERSION" ]; then source="$essentials"; fi', publish)
        self.assertIn('docker buildx imagetools create -t "$target" "$source-amd64" "$source-arm64"', publish)
        self.assertNotIn("core-", publish)
        self.assertNotIn("essentials-curated", self.docker)


if __name__ == "__main__":
    unittest.main()
