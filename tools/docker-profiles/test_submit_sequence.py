import unittest
from unittest.mock import patch

import smoke


class SubmitSequenceTests(unittest.TestCase):
    def test_stock_sequence_and_write_line_use_only_modern_keys(self):
        catalog = {key: [{"headVersionId": key}] for key in ("Elsa.Sequence", "Elsa.WriteLine")}
        draft = {"definition": {"id": "definition"}, "version": {"id": "version"}}
        with patch.object(smoke, "matching_activities", side_effect=lambda container, key: catalog.get(key, [])), \
             patch.object(smoke, "read_json", return_value=draft) as request:
            line = smoke.profile_activity("current", smoke.WRITE_LINE, "write-line", {"text": "marker"})
            smoke.submit_lean_sequence("current", "stock fixture", [line])

        root = request.call_args.args[2]["state"]["rootActivity"]
        self.assertEqual(root["activityVersionId"], "Elsa.Sequence")
        self.assertEqual(root["structure"]["payload"]["activities"][0]["activityVersionId"], "Elsa.WriteLine")
