"""Core Server and Studio smoke logic that needs no Docker: positive and negative product checks (#6619)."""

import contextlib
import importlib.util
import io
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest import mock
import zipfile

import smoke
from core_pair import signs_in as core_pair_signs_in

ROOT = Path(__file__).resolve().parents[2]
STUDIO = ROOT / "studio/docker/profiles"
VERSION = "1.0.0-test.1"


def load(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


studio_smoke = load("studio_profile_smoke", STUDIO / "essentials/smoke.py")
studio_prepare = load("studio_profile_prepare", STUDIO / "essentials/prepare.py")


def capability(capability_id, *rels):
    return capability_id, {"id": capability_id, "links": [{"rel": rel} for rel in rels]}


class CoreServerSmokeTests(unittest.TestCase):
    def setUp(self):
        self.capabilities = dict([
            capability("elsa.api.expressions", "expression-descriptors", "variable-types", "conversion-profiles"),
            capability("elsa.api.workflow-design", "definitions", "transform-preview"),
            capability("elsa.api.runtime", "instances", "executables", "platforms"),
        ])
        self.expressions = {"Literal", "JavaScript"}
        self.addable = {smoke.WRITE_LINE, smoke.RUN_JAVASCRIPT, "Elsa.Activities.Formatting.Activities.Format"}
        # What a Core host lists: Create User Task is a primitive, listed but unavailable without User Tasks.
        self.all = {**dict.fromkeys(self.addable, True), "Elsa.Activities.Primitives.Activities.Transform": True,
                    smoke.CREATE_USER_TASK: False}

    def check(self, capabilities=None, expressions=None, addable=None, all_types=None, status=404):
        return smoke.check_core_profile(capabilities or self.capabilities, expressions or self.expressions,
                                        addable or self.addable, all_types or self.all, status)

    def assertRefused(self, message, **change):
        with self.assertRaises(RuntimeError) as raised:
            self.check(**change)
        self.assertIn(message, str(raised.exception))

    def test_core_serves_javascript_without_triggers_or_user_tasks(self):
        result = self.check()["core"]
        self.assertEqual(result["expressionTypes"], ["JavaScript", "Literal"])
        self.assertEqual(result["javaScriptActivity"], "Elsa.RunJavaScript")
        self.assertEqual(result["standaloneTriggerCatalog"], 404)
        self.assertEqual(result["unavailableUserTaskActivities"], [smoke.CREATE_USER_TASK])
        self.assertEqual(self.check(all_types=dict.fromkeys(self.addable, True))["core"]["unavailableUserTaskActivities"], [])

    def test_core_must_serve_javascript(self):
        without_descriptors = dict(self.capabilities)
        without_descriptors.update([capability("elsa.api.expressions", "variable-types")])
        self.assertRefused("did not advertise the expression descriptors", capabilities=without_descriptors)
        missing = {key: value for key, value in self.capabilities.items() if key != "elsa.api.expressions"}
        self.assertRefused("did not advertise the expression descriptors", capabilities=missing)
        self.assertRefused("did not list the JavaScript expression type", expressions={"Literal", "Liquid"})
        self.assertRefused("did not offer Elsa.RunJavaScript",
                           addable=self.addable - {smoke.RUN_JAVASCRIPT})

    def test_core_must_not_serve_triggers(self):
        for capability_id in ("elsa.api.standalone-triggers", "elsa.http.workflow-endpoints"):
            with self.subTest(capability=capability_id):
                self.assertRefused(f"advertised trigger capabilities: ['{capability_id}']",
                                   capabilities=dict(self.capabilities, **dict([capability(capability_id)])))
        for status in (200, 401, 500):
            with self.subTest(status=status):
                self.assertRefused(f"served the standalone trigger catalog with HTTP {status}", status=status)
        for kind, type_key in smoke.OPTIONAL_TRIGGER_ACTIVITIES.items():
            with self.subTest(trigger=kind):
                self.assertRefused(f"lists concrete trigger activities: ['{type_key}']",
                                   addable=self.addable | {type_key})
                # A host with trigger packages can list the definitions unavailable; Core installs none.
                self.assertRefused(f"lists concrete trigger activities: ['{type_key}']",
                                   all_types={**self.all, type_key: False})

    def test_core_must_not_serve_templates_elsa3_import_or_attention(self):
        templates = dict(self.capabilities, **dict([capability("elsa.api.workflow-design", "definitions", "workflow-templates")]))
        self.assertRefused("advertised the workflow template catalog", capabilities=templates)
        for capability_id in ("elsa.api.elsa3-import", "elsa.api.attention"):
            with self.subTest(capability=capability_id):
                self.assertRefused(f"advertised Elsa 3 import or Attention: ['{capability_id}']",
                                   capabilities=dict(self.capabilities, **dict([capability(capability_id)])))

    def test_core_foundation_host_must_not_carry_attention(self):
        def deps(*libraries):
            return json.dumps({"libraries": dict.fromkeys(libraries, {})})
        with mock.patch.object(smoke, "read_image_file", return_value=deps("Elsa.Workflows.Core/4.0.0")) as read:
            smoke.verify_foundation_host_without_attention("sha256:core")
        read.assert_called_once_with("sha256:core", "/app/Elsa.Foundation.Host.deps.json")
        with mock.patch.object(smoke, "read_image_file", return_value=deps("Elsa.Attention.Core/4.0.0")):
            with self.assertRaisesRegex(RuntimeError, "carries Elsa.Attention.Core"):
                smoke.verify_foundation_host_without_attention("sha256:core")

    def test_core_must_not_serve_user_tasks_or_forms(self):
        cases = [
            (dict([capability("elsa.api.user-tasks")]), "elsa.api.user-tasks"),
            (dict([capability("elsa.api.forms", "definitions")]), "elsa.api.forms"),
            (dict([capability("elsa.api.workflow-design", "form-definitions")]), "elsa.api.workflow-design#form-definitions"),
            (dict([capability("elsa.api.runtime", "user-task")]), "elsa.api.runtime#user-task"),
        ]
        for change, named in cases:
            with self.subTest(named=named):
                self.assertRefused(f"advertised User Tasks or Forms: ['{named}']",
                                   capabilities=dict(self.capabilities, **change))
        self.assertTrue(smoke.USER_TASK_OR_FORM_TYPE.search(smoke.CREATE_USER_TASK))
        for type_key in (smoke.CREATE_USER_TASK, "Elsa.UserTasks.Activities.CompleteTask",
                         "Elsa.Activities.Forms.Activities.ShowForm", "Elsa.Form.Activities.Submit"):
            with self.subTest(type_key=type_key):
                self.assertRefused(f"offers User Task or Forms activities: ['{type_key}']",
                                   all_types={**self.all, type_key: True})
                self.assertRefused(f"offers User Task or Forms activities: ['{type_key}']",
                                   addable=self.addable | {type_key})

    def test_core_must_serve_the_identity_api_and_token_issuer(self):
        """The paired Studio needs both bootstrap and a cookie-to-bearer token exchange (#6619)."""
        self.assertEqual(smoke.CORE_REQUIRED_PACKAGES,
                         ("elsa.foundation.identity.api", "elsa.foundation.identity.openiddict"))
        lock = {"generatedAt": "2026-12-10T00:00:00Z", "packages": [
            {"id": "Elsa.Foundation.Identity", "version": "1", "feed": "profile-packages"}]}

        def baked(*extra):
            document = {"generatedAt": lock["generatedAt"], "packages": lock["packages"] + [
                {"id": name, "version": "1", "feed": "profile-packages"} for name in extra]}
            manifest = {"schemaVersion": "1.0", "generatedAtUtc": document["generatedAt"], "packages": [
                {"id": item["id"], "version": item["version"], "sourceHint": item["feed"]} for item in document["packages"]]}
            return mock.patch.object(smoke, "read_image_file", side_effect=lambda image, path: json.dumps(
                document if path.endswith("lock.json") else manifest))

        with baked("Elsa.Foundation.Identity.Api", "Elsa.Foundation.Identity.OpenIddict"):
            self.assertEqual(smoke.verify_manifest("sha256:core", "/m.json", "/nuplane.lock.json",
                                                   smoke.CORE_REQUIRED_PACKAGES), 3)
        with baked("Elsa.Foundation.Identity.Api"), self.assertRaisesRegex(
                RuntimeError, r"omits required provider archives: \['elsa.foundation.identity.openiddict'\]"):
            smoke.verify_manifest("sha256:core", "/m.json", "/nuplane.lock.json", smoke.CORE_REQUIRED_PACKAGES)

    def test_uncounted_incidents_are_not_incidents(self):
        self.assertEqual(smoke.incident_count({"incidentCount": None}), 0)
        self.assertEqual(smoke.incident_count({}), 0)
        self.assertEqual(smoke.incident_count({"incidentCount": 0}), 0)
        self.assertEqual(smoke.incident_count({"incidentCount": 2}), 2)

    def test_core_runs_a_javascript_write_line(self):
        text, output = smoke.write_line_text(smoke.CORE, "marker")
        self.assertEqual(text, {"value": '"marker-" + (6 * 7)', "expressionType": "JavaScript"})
        self.assertEqual(output, "marker-42")
        self.assertNotIn(output, text["value"])
        for variant in (None, smoke.ESSENTIALS, "elsa3-import"):
            with self.subTest(variant=variant):
                self.assertEqual(smoke.write_line_text(variant, "marker"),
                                 ({"value": "marker", "expressionType": "Literal"}, "marker"))

    def test_core_variant_omits_trigger_definitions(self):
        """The Core variant runs one smoke whose run_workflow also searches the full definition catalog."""
        for resume in (False, True):
            with self.subTest(resume=resume):
                self.check_core_variant(resume)

    def check_core_variant(self, resume):
        command = ["smoke.py", "image", "--variant", "core"]
        if resume:
            command.append("--verify-core-resume")
        image = json.dumps({"Id": "sha256:image", "Config": {"Labels": {}}})
        with tempfile.TemporaryDirectory() as temporary, \
                mock.patch.object(sys, "argv", command), \
                mock.patch.object(smoke, "docker", return_value=image), \
                mock.patch.object(smoke, "verify_pinned_packages", return_value=7) as pinned, \
                mock.patch.object(smoke, "disposable_signing_key", return_value="private-test-key") as signing, \
                mock.patch.object(smoke, "smoke") as run, \
                mock.patch.object(smoke, "verify_foundation_host_without_attention") as foundation, \
                mock.patch.object(smoke.tempfile, "TemporaryDirectory", return_value=contextlib.nullcontext(temporary)):
            smoke.main()
            args = run.call_args.args[0]
            environment = Path(temporary, "smoke.env").read_text()
            self.assertEqual(Path(temporary, "smoke.env").stat().st_mode & 0o777, 0o600)
        pinned.assert_called_once_with("sha256:image", allow_add_ons=False,
                                       required_packages=("elsa.foundation.identity.api", "elsa.foundation.identity.openiddict"))
        signing.assert_called_once_with()
        self.assertIn(f"{smoke.SHELL_FEATURES}FoundationIdentityOpenIddict__SigningKey=private-test-key", environment)
        self.assertRegex(environment, rf"{smoke.SHELL_FEATURES}FoundationIdentityOpenIddict__EncryptionKey=[0-9a-f]{{64}}")
        self.assertNotIn("FoundationIdentityOpenIddict__EncryptionKey=private-test-key", environment)
        foundation.assert_called_once_with("sha256:image")
        run.assert_called_once_with(args, verify_resume=resume)
        self.assertEqual(args.pinned_package_count, 7)
        self.assertIn(smoke.CORE, smoke.ACTOR_PROFILES)
        self.assertEqual(args.expect_activity, [smoke.RUN_JAVASCRIPT])
        self.assertEqual(args.omit_activity, list(smoke.OPTIONAL_TRIGGER_ACTIVITIES.values()))
        self.assertEqual(args.omit_trigger, ["http", "cron", "timer"])
        self.assertEqual(args.expect_trigger, [])
        self.assertNotIn("Secrets__EncryptionKey", environment)
        self.assertNotIn("ModuleManagement", environment)

    def test_postgresql_shell_settings_match_the_preset(self):
        """The migration tool reads the providers from the JSON file, the host from the environment preset."""
        preset = {name: value for name, _, value in (line.partition("=") for line in
                                                     (smoke.ESSENTIALS_PRESETS / "postgresql.env").read_text().splitlines())
                  if name.endswith("__Provider")}
        settings = json.loads((ROOT / "docker/profiles/essentials/shells.PostgreSql.json").read_text())
        features = settings["CShells"]["Shells"]["default"]["Features"]
        self.assertEqual({"Elsa__Persistence__EntityFramework__Provider": settings["Elsa"]["Persistence"]["EntityFramework"]["Provider"],
                          **{f"{smoke.SHELL_FEATURES}{name}__Provider": feature["Provider"] for name, feature in features.items()}}, preset)

    def test_variants_are_the_canonical_profile_names(self):
        """--variant offers essentials, elsa3-import and core, and refuses the retired essentials-curated name."""
        self.assertEqual(smoke.ESSENTIALS, "essentials")
        self.assertFalse(hasattr(smoke, "LEAN"))
        self.assertEqual(smoke.ESSENTIALS_PRESETS, ROOT / "docker/profiles/essentials/presets")
        self.assertEqual(sorted(path.name for path in smoke.ESSENTIALS_PRESETS.iterdir()), ["postgresql.env", "sqlite.env"])
        self.assertEqual(smoke.ACTOR_PROFILES, {"essentials", "elsa3-import", "core"})
        image = json.dumps({"Id": "sha256:image", "Config": {"Labels": {}}})
        for variant in ("essentials", "elsa3-import", "core"):
            with self.subTest(variant=variant), \
                    mock.patch.object(smoke, "docker", return_value=image), \
                    mock.patch.object(smoke, "verify_profile") as verify, \
                    mock.patch.object(sys, "argv", ["smoke.py", "image", "--variant", variant]):
                smoke.main()
                self.assertEqual(verify.call_args.args[0].variant, variant)
        for variant in ("essentials-curated", "lean"):
            with self.subTest(variant=variant), \
                    mock.patch.object(sys, "argv", ["smoke.py", "image", "--variant", variant]), \
                    contextlib.redirect_stderr(io.StringIO()) as error, \
                    self.assertRaises(SystemExit) as raised:
                smoke.main()
            self.assertEqual(raised.exception.code, 2)
            self.assertIn("invalid choice", error.getvalue())



class CoreSignInTests(unittest.TestCase):
    """What Core Studio reads from the matching Server to sign in: bootstrap discovery, then the session (#6619)."""

    def setUp(self):
        self.provider = {"id": smoke.LOCAL_IDENTITY_PROVIDER, "kind": smoke.LOCAL_IDENTITY_KIND,
                         "displayName": "Elsa", "isDefault": True, "enabled": True,
                         "challenge": {"url": smoke.LOGIN_PATH, "method": "GET", "scheme": "Elsa.Identity"}}
        self.bootstrap = {"ownershipMode": "Foundation", "providers": [self.provider]}
        self.anonymous = {"status": "anonymous", "roles": [], "permissions": []}
        self.signed_in = {"status": "authenticated", "subject": "admin", "roles": [], "permissions": []}

    def check(self, bootstrap=None, anonymous=None, signed_in=None):
        return smoke.check_core_sign_in(self.bootstrap if bootstrap is None else bootstrap,
                                        anonymous or self.anonymous, signed_in or self.signed_in)

    def assertRefused(self, message, **change):
        with self.assertRaises(RuntimeError) as raised:
            self.check(**change)
        self.assertIn(message, str(raised.exception))

    def test_bootstrap_discovers_the_local_provider_and_the_session_follows_sign_in(self):
        self.assertEqual(self.check(), {"identity": {
            "bootstrapPath": "/_elsa/identity/bootstrap", "provider": "aspnetcore-identity", "kind": "password",
            "default": True, "challengeUrl": "/_elsa/identity/login", "sessionPath": "/_elsa/identity/session",
            "anonymousSession": "anonymous", "signedInSession": "authenticated"}})
        self.assertTrue(core_pair_signs_in(self.check()))
        self.assertFalse(core_pair_signs_in({}))

    def test_studio_signs_in_with_the_default_enabled_provider_else_the_first_enabled_one(self):
        other = dict(self.provider, id="company", kind="oidc", isDefault=False)
        disabled = dict(other, id="retired", isDefault=True, enabled=False)
        # Studio takes an enabled default, so the local provider wins even listed last.
        self.assertEqual(self.check({"providers": [other, disabled, self.provider]})["identity"]["provider"],
                         "aspnetcore-identity")
        # With no default it takes the first enabled provider, which here is not the local one.
        self.assertRefused("did not discover the local sign-in provider: company (oidc)",
                           bootstrap={"providers": [other, dict(self.provider, isDefault=False)]})
        self.assertEqual(self.check({"providers": [disabled, dict(self.provider, isDefault=False)]})["identity"]["default"],
                         False)

    def test_bootstrap_without_a_working_local_provider_is_refused(self):
        for bootstrap, message in [
            (None, "did not list its providers"),
            ({}, "did not list its providers"),
            ({"providers": "none"}, "did not list its providers"),
            ({"providers": []}, "listed no enabled sign-in provider"),
            ({"providers": [dict(self.provider, enabled=False)]}, "listed no enabled sign-in provider"),
            ({"providers": [dict(self.provider, id="other")]}, "did not discover the local sign-in provider: other (password)"),
            ({"providers": [dict(self.provider, kind="oidc")]}, "did not discover the local sign-in provider"),
            ({"providers": [dict(self.provider, challenge=None)]}, "did not challenge the local login page"),
            ({"providers": [dict(self.provider, challenge={"url": "/elsewhere", "method": "GET"})]},
             "did not challenge the local login page"),
            ({"providers": [dict(self.provider, challenge={"url": smoke.LOGIN_PATH, "method": "POST"})]},
             "did not challenge the local login page"),
        ]:
            with self.subTest(message=message, bootstrap=bootstrap):
                with self.assertRaises(RuntimeError) as raised:
                    smoke.check_core_sign_in(bootstrap, self.anonymous, self.signed_in)
                self.assertIn(message, str(raised.exception))

    def test_the_session_must_be_anonymous_before_and_authenticated_after_sign_in(self):
        self.assertRefused("was not anonymous before sign-in: authenticated", anonymous=self.signed_in)
        self.assertRefused("did not follow the sign-in: anonymous", signed_in=self.anonymous)
        self.assertRefused("did not follow the sign-in: None", signed_in={"roles": []})

    def test_verify_reads_bootstrap_then_both_sessions_through_the_container(self):
        calls = []

        def read(container, path, data=None, *, authenticated=True):
            calls.append((container, path, authenticated))
            return {smoke.IDENTITY_BOOTSTRAP_PATH: self.bootstrap,
                    smoke.IDENTITY_SESSION_PATH: self.signed_in if authenticated else self.anonymous}[path]

        with mock.patch.object(smoke, "read_json", side_effect=read):
            result = smoke.verify_core_sign_in("core-smoke")
        self.assertEqual(calls, [("core-smoke", "/_elsa/identity/bootstrap", False),
                                 ("core-smoke", "/_elsa/identity/session", False),
                                 ("core-smoke", "/_elsa/identity/session", True)])
        self.assertEqual(result["identity"]["signedInSession"], "authenticated")
        # A server without the Identity API answers 404, which the smoke reports with the path that failed.
        failing = mock.Mock(side_effect=smoke.ProfileRequestError(smoke.IDENTITY_BOOTSTRAP_PATH, 404, ""))
        with mock.patch.object(smoke, "read_json", failing), self.assertRaisesRegex(
                RuntimeError, "/_elsa/identity/bootstrap returned HTTP 404"):
            smoke.verify_core_sign_in("core-smoke")

    def test_core_variant_runs_the_sign_in_check_after_the_profile_check(self):
        source = Path(smoke.__file__).read_text()
        self.assertLess(source.index("results.update(verify_core_profile(container))"),
                        source.index("results.update(verify_core_sign_in(container))"))


class CoreStudioSmokeTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.lab = Path(temp.name)
        archives = self.lab / "archives"
        archives.mkdir()
        packages = set()
        for profile in ("core", "essentials"):
            packages.update((STUDIO / profile / "packages.txt").read_text().split())
        for package in packages:
            with zipfile.ZipFile(archives / f"{package}.{VERSION}.nupkg", "w") as archive:
                archive.writestr(f"{package}.nuspec", f"<package><metadata><id>{package}</id>"
                                 f"<version>{VERSION}</version></metadata></package>")
        self.contexts = {}
        for profile in ("core", "essentials"):
            self.contexts[profile] = self.lab / profile
            subprocess.run([sys.executable, STUDIO / "essentials/prepare.py", archives, "--profile-source",
                            STUDIO / profile, "--version", VERSION, "--output", self.contexts[profile]], check=True)

    def test_feed_names_match_the_profile_assembler(self):
        self.assertEqual(studio_smoke.PROFILE_FEEDS, studio_prepare.PROFILE_FEEDS)

    def test_core_expectations_come_from_the_core_context(self):
        expected = studio_smoke.profile_expectations("core", self.contexts["core"])
        self.assertEqual(expected["feed"], "studio-core-packages")
        self.assertEqual(expected["curated"], {
            "Elsa.Studio.ExpressionEditors.JavaScript": (VERSION, "studio-core-packages"),
            "Elsa.Studio.Workflows": (VERSION, "studio-core-packages")})
        self.assertEqual(expected["modules"], {"Elsa.Studio.ExpressionEditors.JavaScript", "Elsa.Studio.Workflows",
                                               "Elsa.Studio.Backends", "Elsa.Studio.FeatureManagement"})
        shells = json.loads((STUDIO / "core/settings/shells.json").read_bytes())
        self.assertEqual(expected["features"], set(shells["CShells"]["Shells"]["Default"]["Features"]) | {"Events"})
        for path in expected["archives"].values():
            self.assertTrue(path.is_file(), path)
        essentials = studio_smoke.profile_expectations("essentials", self.contexts["essentials"])
        self.assertEqual(essentials["feed"], "studio-essentials-packages")
        self.assertLessEqual(set(studio_smoke.CORE_EXCLUDED) - {studio_smoke.ADD_ON_MODULE}, essentials["modules"])

    def test_a_context_serves_only_its_own_profile(self):
        for profile, context in (("core", "essentials"), ("essentials", "core")):
            with self.subTest(profile=profile):
                with self.assertRaisesRegex(RuntimeError, f"belongs to Studio host 'studio-{context}', not the {profile}"):
                    studio_smoke.profile_expectations(profile, self.contexts[context])
        lock = self.contexts["core"] / "profile/nuplane.lock.json"
        data = json.loads(lock.read_bytes())
        data["packages"][0]["feed"] = "studio-essentials-packages"
        lock.write_text(json.dumps(data))
        with self.assertRaisesRegex(RuntimeError, "must pin every package to studio-core-packages"):
            studio_smoke.profile_expectations("core", self.contexts["core"])

    def test_core_modules(self):
        expected = studio_smoke.profile_expectations("core", self.contexts["core"])
        result = studio_smoke.check_core_modules(expected["modules"], expected["features"])
        self.assertEqual(result["javaScriptEditor"], "Elsa.Studio.ExpressionEditors.JavaScript")
        with self.assertRaisesRegex(RuntimeError, "did not load Elsa.Studio.ExpressionEditors.JavaScript"):
            studio_smoke.check_core_modules(expected["modules"] - {studio_smoke.CORE_MODULE}, expected["features"])
        for module, feature in studio_smoke.CORE_EXCLUDED.items():
            with self.subTest(module=module):
                with self.assertRaisesRegex(RuntimeError, rf"modules \['{module}'\] or features \[\]"):
                    studio_smoke.check_core_modules(expected["modules"] | {module}, expected["features"])
                with self.assertRaisesRegex(RuntimeError, rf"modules \[\] or features \['{feature}'\]"):
                    studio_smoke.check_core_modules(expected["modules"], expected["features"] | {feature})

    def test_the_add_on_belongs_to_essentials_only(self):
        script = STUDIO / "essentials/smoke.py"
        for arguments in (["--profile", "core", "--add-on", "add-on.nupkg"], [], ["--profile", "essentials"]):
            with self.subTest(arguments=arguments):
                result = subprocess.run([sys.executable, script, "image", "--context", "context", "--output",
                                         self.lab / "out", *arguments], capture_output=True, text=True)
                self.assertEqual(result.returncode, 2, result.stderr)
                self.assertIn("--add-on is required for the essentials profile and not accepted for core", result.stderr)
        self.assertFalse((self.lab / "out").exists())


if __name__ == "__main__":
    unittest.main()
