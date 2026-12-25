"""What the Core server recipe installs and enables, and what it leaves out."""

import importlib.util
import json
from pathlib import Path
import unittest

SERVER = Path(__file__).resolve().parents[2] / "docker/profiles"


def data(path):
    return json.loads(path.read_bytes())


class CoreRecipeTests(unittest.TestCase):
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
                         'JavaScriptEndpoints', 'ExpressionsApi', 'WorkflowsRuntimeKernelHosting'} <= enabled)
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
                         'PreparedStandaloneScheduleTriggers', 'WorkflowsRuntimeKernelUserTasksApi', 'UserTasksRuntime'}.isdisjoint(enabled))


if __name__ == '__main__':
    unittest.main()
