import json
import unittest

from stored_data import find_unexplained, find_unversioned

STORED_DATA = "foundation/Persistence/tests/StoredData"
NOTES = f"{STORED_DATA}/Changes/"
CONTRACT = f"{STORED_DATA}/Contracts/Orders.txt"
ACTIVITIES = "modules/Activities/tests/Design/Tests/Contracts/activity-contract-surface.baseline.json"
HASHES = "foundation/Serialization/tests/HashVectors/order-hash-vectors.json"
EXECUTABLE = "modules/Workflows/tests/Publishing/Api/Tests/Fixtures/CompilerGoldens/order.json"
NOTE = """# Orders keep the customer by id

## What changes and why
Orders.txt: `customer` becomes `customerId`, because names change.

## What happens to stored data
Nothing is stored yet.
"""


def contract(*lines, heading="orders.Payload"):
    return "\n".join([heading, *(f"  {line}" for line in lines), ""])


def activities(key="Elsa.Order", uiHint=None, port="Done", version="1.2.0", contractHash="A1"):
    member = {"key": "Item", "type": "String", "collectionKind": "Single", "uiHint": uiHint}
    return json.dumps({"activities": [
        {"activityTypeKey": key, "version": version, "contractHash": contractHash, "inputs": [member], "outputs": [], "outcomes": {"ports": [port]}, "structure": None}]})


def hashes(expected="abc", type="Elsa.OrderHash"):
    return json.dumps([{"name": "one", "type": type, "canonical": "{}", "expected": expected}])


class StoredDataTests(unittest.TestCase):
    base = {
        CONTRACT: contract("$.customer: string", "$.state: string {Open, Paid}"),
        ACTIVITIES: activities(),
        HASHES: hashes(),
        EXECUTABLE: '{"hash": "abc"}'
    }

    def unexplained(self, *changes):
        head = dict(self.base)
        for path, text in changes:
            head[path] = text
        return [name for name, _ in find_unexplained(self.base, head)]

    def test_a_renamed_member_fails(self):
        self.assertEqual(["Orders.txt"], self.unexplained((CONTRACT, contract("$.customerId: string", "$.state: string {Open, Paid}"))))

    def test_a_renamed_enum_value_fails(self):
        self.assertEqual(["Orders.txt"], self.unexplained((CONTRACT, contract("$.customer: string", "$.state: string {Open, Settled}"))))

    def test_a_new_member_or_enum_value_passes(self):
        self.assertEqual([], self.unexplained((CONTRACT, contract("$.customer: string", "$.note: string", "$.state: string {Open, Paid, Sent}"))))

    def test_a_new_required_member_fails(self):
        self.assertEqual(["Orders.txt"], self.unexplained(
            (CONTRACT, contract("$.customer: string", "$.note: required", "$.note: string", "$.state: string {Open, Paid}"))))

    def test_a_required_member_of_a_new_object_passes(self):
        self.assertEqual([], self.unexplained(
            (CONTRACT, contract("$.address.city: required", "$.address.city: string", "$.customer: string", "$.state: string {Open, Paid}"))))

    def test_a_member_that_is_no_longer_required_passes(self):
        before = {CONTRACT: contract("$.customer: required", "$.customer: string")}
        self.assertEqual([], find_unexplained(before, {CONTRACT: contract("$.customer: string")}))

    def test_an_enum_value_stored_as_a_number_may_get_another_name_but_no_other_number(self):
        for lines in (lambda *values: values, lambda *values: [f"$.state: integer {{{', '.join(values)}}}"]):
            before = {CONTRACT: contract(*lines("0 Open", "1 Paid"))}
            self.assertEqual([], find_unexplained(before, {CONTRACT: contract(*lines("0 Open", "1 Settled", "2 Sent"))}))
            for after in (("0 Open", "1 Sent", "2 Paid"), ("0 Paid", "1 Open"), ("0 Open",)):
                self.assertEqual(1, len(find_unexplained(before, {CONTRACT: contract(*lines(*after))})), after)

    def test_an_activity_with_its_own_version_needs_a_new_one_for_another_contract(self):
        def unversioned(before, after):
            return find_unversioned({ACTIVITIES: activities(**before)}, {ACTIVITIES: activities(**after)})
        self.assertEqual(["Elsa.Order 1.2.0"], unversioned({}, {"contractHash": "B2"}))
        self.assertEqual([], unversioned({}, {"contractHash": "B2", "version": "1.3.0"}))
        self.assertEqual([], unversioned({}, {"uiHint": "combobox"}))
        self.assertEqual([], unversioned({"version": "4.0.0-dev"}, {"version": "4.0.0-dev", "contractHash": "B2"}))

    def test_a_contract_may_move_to_another_file(self):
        self.assertEqual([], self.unexplained((CONTRACT, ""), (f"{STORED_DATA}/Contracts/Sales.txt", self.base[CONTRACT])))

    def test_a_renamed_activity_or_outcome_fails(self):
        self.assertEqual([ACTIVITIES.split("/")[-1]], self.unexplained((ACTIVITIES, activities(key="Elsa.PlaceOrder"))))
        self.assertEqual([ACTIVITIES.split("/")[-1]], self.unexplained((ACTIVITIES, activities(port="Finished"))))

    def test_another_editor_for_an_input_passes(self):
        self.assertEqual([], self.unexplained((ACTIVITIES, activities(uiHint="dropdown"))))

    def test_another_hash_fails_but_another_class_for_it_passes(self):
        self.assertEqual(["order-hash-vectors.json"], self.unexplained((HASHES, hashes(expected="def"))))
        self.assertEqual([], self.unexplained((HASHES, hashes(type="Elsa.Sales.OrderHash"))))

    def test_another_executable_fails(self):
        self.assertEqual(["order.json"], self.unexplained((EXECUTABLE, '{"hash": "def"}')))

    def test_a_note_that_names_the_file_explains_the_change(self):
        renamed = (CONTRACT, contract("$.customerId: string"))
        self.assertEqual([], self.unexplained(renamed, (f"{NOTES}customer-id.md", NOTE)))
        self.assertEqual(["Orders.txt"], self.unexplained(renamed, (f"{NOTES}customer-id.md", NOTE.replace("Orders.txt", "Sales.txt"))))
        self.assertEqual(["Orders.txt"], self.unexplained(renamed, (f"{NOTES}customer-id.md", NOTE.replace("Orders.txt", "Sales-Orders.txt"))))
        self.assertEqual(["Orders.txt"], self.unexplained(renamed, (f"{NOTES}customer-id.md", NOTE.replace("Nothing is stored yet.", ""))))

    def test_an_older_note_explains_nothing(self):
        base = {**self.base, f"{NOTES}customer-id.md": NOTE}
        head = {**base, CONTRACT: contract("$.customerId: string"), f"{NOTES}customer-id.md": f"{NOTE}More."}
        self.assertEqual(["Orders.txt"], [name for name, _ in find_unexplained(base, head)])


if __name__ == "__main__":
    unittest.main()
