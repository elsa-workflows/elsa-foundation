"""What the Core server recipe installs and enables, and what it leaves out."""

import json
from pathlib import Path
import unittest

import server_recipe

SERVER = server_recipe.ROOT / server_recipe.SERVER


def data(path):
    return json.loads(path.read_bytes())


class CoreRecipeTests(unittest.TestCase):
    def test_core_capability_inputs(self):
        roots = [line.split()[0] for line, _ in server_recipe.expand_pack_references(
            SERVER / 'core/packages.txt', SERVER / 'packs')]
        self.assertEqual(len(set(roots)), len(roots))
        self.assertTrue({'Elsa.Activities.Scripting', 'Elsa.Expressions.JavaScript', 'Elsa.Expressions.JavaScript.Jint',
                         'Elsa.Workflows.Runtime.Api.JavaScript', 'Elsa.Workflows.Design.JavaScript'} <= set(roots))
        self.assertTrue({'Elsa.Activities.Http', 'Elsa.Workflows.Runtime.Http', 'Elsa.Activities.Scheduling'}.isdisjoint(roots))
        # Studio exchanges its cookie session for a bearer before calling the workflow list (#6619).
        self.assertTrue({'Elsa.Foundation.Identity.Api', 'Elsa.Foundation.Identity.OpenIddict'} <= set(roots))
        features = data(SERVER / 'core/shells.json')['CShells']['Shells']['default']['Features']
        enabled = {k for k, v in features.items() if v is not False}
        self.assertTrue({'JavaScriptExpressions', 'JavaScriptJintEngine', 'ActivitiesScripting', 'JavaScriptWorkflowsDesign',
                         'JavaScriptEndpoints', 'ExpressionsApi', 'WorkflowsRuntimeHosting'} <= enabled)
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
        self.assertTrue({'ActivitiesHttp', 'ActivitiesScheduling', 'StandaloneTriggersApi',
                         'StandaloneEventTriggerAuthoring', 'StandaloneHttpTriggerAuthoring', 'StandaloneScheduleTriggerAuthoring',
                         'PreparedStandaloneScheduleTriggers', 'WorkflowsRuntimeUserTasksApi', 'UserTasksRuntime'}.isdisjoint(enabled))


if __name__ == '__main__':
    unittest.main()
