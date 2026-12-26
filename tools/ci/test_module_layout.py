import unittest

from module_layout import Layout, find_problems

SAMPLE = "modules/Sample/src/Elsa.Sample/"
OTHER = "modules/Other/src/"
PROJECT = {f"{SAMPLE}Elsa.Sample.csproj": "<Project />"}


def source(path, body="", root="Elsa.Sample", using=""):
    folder = path.rsplit("/", 1)[0].replace("/", ".") if "/" in path else ""
    return {f"{SAMPLE}{path}": f"{using}\nnamespace {root}{'.' + folder if folder else ''};\n{body}"}


def problems(head, base=None, moved=None):
    return [problem for _, problem in find_problems(Layout({**PROJECT, **(base or {})}), Layout({**PROJECT, **head}), moved or {})]


class FolderTests(unittest.TestCase):
    def test_a_type_folder_fails_in_a_module_without_one(self):
        self.assertEqual(["Models/ is named after a kind of type. Name the folder after what the code does."],
                         problems(source("Models/Order.cs")))

    def test_a_module_that_has_not_moved_is_not_checked(self):
        old = source("Models/Order.cs")
        self.assertEqual([], problems({**old, **source("Services/Orders.cs", root="Wrong")}, base=old))

    def test_a_module_that_moves_as_a_whole_is_not_checked(self):
        old = source("Models/Order.cs", root="Wrong")
        new = {path.replace("/Sample/", "/Renamed/"): text for path, text in old.items()}
        moved = dict(zip(new, old))
        self.assertEqual([], problems(new, base=old, moved=moved))

    def test_the_change_that_moves_a_module_is_checked(self):
        self.assertEqual(1, len(problems(source("Orders/Order.cs", root="Wrong"), base=source("Models/Order.cs"))))

    def test_a_folder_that_names_what_the_code_does_passes(self):
        self.assertEqual([], problems(source("Orders/Order.cs")))


class NamespaceTests(unittest.TestCase):
    def test_a_namespace_that_differs_from_the_folder_fails(self):
        self.assertEqual(["The namespace is Wrong.Orders, but the folder says Elsa.Sample.Orders."],
                         problems(source("Orders/Order.cs", root="Wrong")))

    def test_an_existing_difference_passes_until_the_file_moves(self):
        old = source("Order.cs", root="Wrong")
        self.assertEqual([], problems(old, base=old))
        new = source("Orders/Order.cs", root="Wrong")
        self.assertEqual(1, len(problems(new, base=old, moved={f"{SAMPLE}Orders/Order.cs": f"{SAMPLE}Order.cs"})))

    def test_an_existing_difference_passes_when_the_whole_project_moves(self):
        old = {**PROJECT, **source("Order.cs", root="Wrong")}
        new = {path.replace("/Sample/", "/Renamed/"): text for path, text in old.items()}
        self.assertEqual([], problems(new, base=old, moved=dict(zip(new, old))))

    def test_a_declared_root_namespace_counts(self):
        head = {f"{SAMPLE}Elsa.Sample.csproj": "<RootNamespace>Custom</RootNamespace>", **source("Orders/Order.cs", root="Custom")}
        self.assertEqual([], problems(head))


class SliceTests(unittest.TestCase):
    slices = {**source("Orders/Ship/ShipOrderEndpoint.cs"), **source("Orders/Bill/BillOrderEndpoint.cs")}

    def test_a_slice_that_uses_another_slice_fails(self):
        head = {**self.slices, **source("Orders/Ship/ShipOrder.cs", using="using Elsa.Sample.Orders.Bill;")}
        self.assertEqual([f"This slice uses the slice {SAMPLE}Orders/Bill. Move what both need to {SAMPLE}Orders."], problems(head))
        self.assertEqual([], problems(head, base=head))

    def test_code_above_the_slices_may_use_them(self):
        self.assertEqual([], problems({**self.slices, **source("Orders/Orders.cs", using="using Elsa.Sample.Orders.Bill;")}))


class InterfaceTests(unittest.TestCase):
    contract = source("Orders/IShipper.cs", "public interface IShipper;")

    def test_one_implementation_fails(self):
        head = {**self.contract, **source("Orders/Shipper.cs", "class Shipper : IShipper;"),
                **source("Orders/Desk.cs", "class Desk<T>(IShipper shipper) : IOther where T : IShipper;")}
        self.assertEqual(["IShipper has at most one implementation, in its own project, and is in no EXTENSION_POINTS.md. "
                          "Use the class itself."], problems(head))
        self.assertEqual([], problems(head, base=self.contract))

    def test_two_implementations_pass(self):
        head = {**self.contract, **source("Orders/Sea.cs", "class Sea(int size) : Base<int>, IShipper;"),
                **source("Orders/Air.cs", "class Air : IShipper\n{\n}")}
        self.assertEqual([], problems(head))

    def test_implementations_with_the_same_name_both_count(self):
        self.assertEqual([], problems({**self.contract, **source("Sea/Shipper.cs", "class Shipper : IShipper;"),
                                       **source("Air/Shipper.cs", "class Shipper : IShipper;")}))

    def test_an_extension_point_passes(self):
        self.assertEqual([], problems({**self.contract, f"{SAMPLE}EXTENSION_POINTS.md": "Implement `IShipper`."}))

    def test_types_that_share_a_base_count_as_implementations(self):
        base = {**self.contract, **source("Orders/Carrier.cs", "abstract class Carrier<T> : IShipper;"),
                **source("Orders/Sea.cs", "class Sea : Carrier<int>;")}
        self.assertEqual(1, len(problems(base)))
        self.assertEqual([], problems({**base, **source("Orders/Air.cs", "class Air : Carrier<int>;")}))

    def test_a_port_that_another_project_implements_passes(self):
        self.assertEqual([], problems({**self.contract, f"{OTHER}Sea/Elsa.Other.Sea.csproj": "<Project />",
                                       f"{OTHER}Sea/Ferry.cs": "namespace Elsa.Other.Sea;\nclass Ferry : IShipper;"}))


if __name__ == "__main__":
    unittest.main()
