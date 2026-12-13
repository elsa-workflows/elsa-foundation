"""Recipe-input tests. Fixture archives contain no executable assemblies or Studio assets."""

import base64
import hashlib
import importlib.util
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[2]
SERVER = ROOT / "docker/profiles"
STUDIO = ROOT / "studio/docker/profiles"
ASSEMBLER = STUDIO / "essentials/prepare.py"
VERSION = "1.0.0-test.1"


def data(path):
    return json.loads(path.read_bytes())


def contents(tree):
    return {p.relative_to(tree): p.read_bytes() for p in tree.rglob("*") if p.is_file()}


class RecipeInputs(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.lab = Path(temp.name)
        self.archives = self.lab / "archives"
        self.archives.mkdir()
        for package in (STUDIO / 'essentials/packages.txt').read_text().split():
            with zipfile.ZipFile(self.archives / f"{package}.{VERSION}.nupkg", "w") as archive:
                archive.writestr(f"{package}.nuspec", f"<package><metadata><id>{package}</id>"
                                 f"<version>{VERSION}</version></metadata></package>")

    def assemble(self, profile, name, error=None):
        output = self.lab / name
        result = subprocess.run([sys.executable, ASSEMBLER, self.archives, "--profile-source", profile,
                                 "--version", VERSION, "--output", output], capture_output=True, text=True)
        if error is not None:
            self.assertNotEqual(result.returncode, 0)
            self.assertIn(error, result.stderr)
            self.assertFalse(output.exists())
        else:
            self.assertEqual(result.returncode, 0, result.stderr)
        return output

    def assert_feed(self, context, profile, expected):
        listed = (profile / 'packages.txt').read_text().split()
        locks = data(context / 'profile/nuplane.lock.json')['packages']
        desired = data(context / 'profile/desired.json')['packages']
        self.assertEqual([entry['id'] for entry in locks], listed)
        self.assertEqual(desired, [dict(id=p, version=VERSION, sourceHint=expected) for p in listed])
        for entry in locks:
            filename = f"{entry['id']}.{VERSION}.nupkg"
            source = (self.archives / filename).read_bytes()
            self.assertEqual((context / 'profile/packages' / filename.lower()).read_bytes(), source)
            self.assertEqual(entry['hash'], 'sha512:' + base64.b64encode(hashlib.sha512(source).digest()).decode())
            self.assertEqual((entry['feed'], entry['version']), (expected, VERSION))
        feeds = data(context / 'nuplane-management.json')['Nuplane']['Setup']['Feeds']
        self.assertEqual([f['Name'] for f in feeds if f.get('Directory', {}).get('Role') == 'Cache'], [expected])

    def test_core_source_travels_with_recipe(self):
        core = STUDIO / 'core'
        self.assertEqual((core / 'profile-id.txt').read_bytes(), b'core\n')
        relocated = shutil.copytree(core, self.lab / 'unrelated-name')
        first = self.assemble(core, 'first')
        second = self.assemble(relocated, 'second')
        self.assert_feed(first, core, 'studio-core-packages')
        self.assertEqual(contents(first), contents(second))

    def test_essentials_marker_and_unmarked_source_match(self):
        essentials = STUDIO / 'essentials'
        self.assertEqual((essentials / 'profile-id.txt').read_bytes(), b'essentials\n')
        first = self.assemble(essentials, 'marked')
        self.assert_feed(first, essentials, 'studio-essentials-packages')
        # A Studio source that predates the marker still assembles as Essentials.
        legacy = shutil.copytree(essentials, self.lab / 'legacy')
        (legacy / 'profile-id.txt').unlink()
        self.assertEqual(contents(first), contents(self.assemble(legacy, 'unmarked')))

    def test_invalid_or_conflicting_identity_leaves_no_output(self):
        core = shutil.copytree(STUDIO / 'core', self.lab / 'source')
        marker = core / 'profile-id.txt'
        for text in ('', 'custom', 'core\nessentials'):
            with self.subTest(text=text):
                marker.write_text(text)
                self.assemble(core, 'invalid', 'Unknown Studio profile identity')
        marker.unlink()
        self.assemble(core, 'missing', 'conflicts with selected feed')
        marker.write_text('core\n')
        path = core / 'settings/nuplane-management.json'
        config = data(path)
        config['Nuplane']['Setup']['Feeds'].append({'Name': 'Studio-Essentials-Packages'})
        path.write_text(json.dumps(config))
        self.assemble(core, 'conflict', 'baked Studio package feed')

    def test_core_capability_inputs(self):
        # Use the builder's pack expansion, not a second implementation of its manifest format.
        spec = importlib.util.spec_from_file_location('server_profile', SERVER / 'prepare.py')
        builder = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(builder)
        roots = [line.split()[0] for line, _ in builder.expand_pack_references(
            SERVER / 'core/packages.txt', SERVER / 'packs')]
        self.assertEqual(len(set(roots)), len(roots))
        self.assertTrue({'Elsa.Activities.Scripting', 'Elsa.Expressions.JavaScript', 'Elsa.Expressions.JavaScript.Jint',
                         'Elsa.Workflows.Runtime.JavaScript', 'Elsa.Workflows.Design.JavaScript'} <= set(roots))
        self.assertTrue({'Elsa.Activities.Http', 'Elsa.Workflows.Runtime.Http', 'Elsa.Activities.Scheduling'}.isdisjoint(roots))
        # Studio exchanges its cookie session for a bearer before calling the workflow list (#6619).
        self.assertTrue({'Elsa.Foundation.Identity.Api', 'Elsa.Foundation.Identity.OpenIddict'} <= set(roots))
        features = data(SERVER / 'core/shells.json')['CShells']['Shells']['default']['Features']
        enabled = {k for k, v in features.items() if v is not False}
        self.assertTrue({'JavaScriptExpressions', 'JavaScriptJintEngine', 'ActivitiesScripting', 'JavaScriptWorkflowsDesign',
                         'JavaScriptEndpoints', 'ExpressionsApi', 'WorkflowsRuntimeKernelOptionalHttpHosting'} <= enabled)
        self.assertTrue({'FoundationIdentityAbstractions', 'FoundationIdentityApi', 'FoundationIdentityAspNetCoreIdentity',
                         'FoundationIdentityOpenIddict'} <= enabled)
        self.assertTrue(features['FoundationIdentityAspNetCoreIdentity']['IsDefault'])
        issuer = features['FoundationIdentityOpenIddict']
        self.assertIs(issuer['IsDevelopmentOrDemo'], False)
        self.assertEqual(issuer['Issuer'], 'https://elsa-identity.local/')
        self.assertEqual(issuer['ConnectionString'], 'Data Source=/app/data/identity.db')
        self.assertNotIn('SigningKey', issuer)
        self.assertNotIn('EncryptionKey', issuer)
        dockerfile = (SERVER / 'core/Dockerfile').read_text()
        self.assertIn('Elsa__Authentication__Enabled=true', dockerfile)
        self.assertIn('Elsa__Identity__OpenIddict__EntityFrameworkCore__Enabled=true', dockerfile)
        self.assertTrue({'KernelActivitiesHttp', 'KernelActivitiesScheduling', 'StandaloneTriggersApi',
                         'StandaloneEventTriggerAuthoring', 'StandaloneHttpTriggerAuthoring', 'StandaloneScheduleTriggerAuthoring',
                         'PreparedStandaloneScheduleTriggers', 'WorkflowsRuntimeKernelUserTasksApi'}.isdisjoint(enabled))
        self.assertFalse(features['WorkflowsRuntimeKernelOptionalHttpHosting'].get('ActorUserTaskWaits', False))
        self.assertEqual(set((STUDIO / 'core/packages.txt').read_text().split()),
                         {'Elsa.Studio.ExpressionEditors.JavaScript', 'Elsa.Studio.Workflows'})
        studio = data(STUDIO / 'core/settings/shells.json')['CShells']['Shells']['Default']['Features']
        self.assertTrue({'WorkflowsStudio', 'JavaScriptExpressionEditorStudio'} <= studio.keys())
        self.assertNotIn('UserTasksStudio', studio)


if __name__ == '__main__':
    unittest.main()
