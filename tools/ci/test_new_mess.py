import unittest

from new_mess import MAX_FILE_BYTES, MAX_SOURCE_LINES, SourceFile, Tree, find_mess, is_mention, is_production

ROOT = "essentials/src/Sample/"
COPIED = "    private static int Total(int[] values)\n    {\n" + "".join(
    f"        values[{index}] = values[{index}] + {index} * 31;\n" for index in range(10)) + "        return values[0];\n    }\n"


def tree(**sources):
    paths = {name if "/" in name else f"{ROOT}{name}.cs": text for name, text in sources.items()}
    return Tree({path: SourceFile(path, text) for path, text in paths.items()
                 if is_production(path) or is_mention(path)})


def problems(base, head, base_sizes=None, head_sizes=None, moved=None):
    return [problem for _, problem in find_mess(base, head, base_sizes or {}, head_sizes or {}, moved or {})]


class UnusedTypeTests(unittest.TestCase):
    def test_a_new_type_nothing_names_fails(self):
        found = problems(tree(), tree(Lonely="/// <see cref=\"Lonely\"/>\npublic sealed class Lonely;\n"))
        self.assertEqual(["Lonely is not used by any production code. Delete it, or use it."], found)

    def test_a_type_that_loses_its_last_use_fails(self):
        lonely = "internal sealed class Lonely;\n"
        found = problems(tree(Lonely=lonely, User="var x = new Lonely();\n"), tree(Lonely=lonely, User="\n"))
        self.assertEqual(1, len(found))

    def test_a_type_that_was_already_unused_passes(self):
        lonely = "internal sealed class Lonely;\n"
        self.assertEqual([], problems(tree(Lonely=lonely), tree(Lonely=lonely + "\n")))

    def test_a_use_in_a_test_does_not_count(self):
        head = tree(**{"Lonely": "internal sealed class Lonely;\n",
                       "essentials/tests/Sample/LonelyTests.cs": "new Lonely();\n"})
        self.assertEqual(1, len(problems(tree(), head)))

    def test_a_list_of_file_names_in_a_tool_does_not_count(self):
        lonely = "internal sealed class Lonely;\n"
        path_map = {"tools/moves/path-map.json": '["src/Sample/Lonely.cs"]\n'}
        self.assertEqual(1, len(problems(tree(), tree(Lonely=lonely, **path_map))))
        self.assertEqual([], problems(tree(Lonely=lonely, **path_map), tree(Lonely=lonely)))

    def test_types_found_by_reflection_or_listed_as_extension_points_pass(self):
        head = tree(**{
            "SampleFeature": "public sealed class SampleFeature : FeatureBase;\n",
            "GetOrderHandler": "internal sealed class GetOrderHandler : IRequestHandler<GetOrder, Order>;\n",
            "PlaceOrderHandler": "internal sealed class PlaceOrderHandler : ICommandHandler<PlaceOrder>;\n",
            "OrderPlacedHandler": "internal sealed class OrderPlacedHandler : IEventHandler<OrderPlaced>;\n",
            "Orders": "[Table]\ninternal sealed class Orders;\n",
            "IHook": "public interface IHook\n{\n}\n",
            f"{ROOT}EXTENSION_POINTS.md": "Implement `IHook`.\n"})
        self.assertEqual([], problems(tree(), head))

    def test_a_type_declared_inside_a_string_passes(self):
        head = tree(Template='[Used]\nclass Template { string s = """\nclass Example\n{\n}\n"""; }\n')
        self.assertEqual([], problems(tree(), head))


class CopiedMethodTests(unittest.TestCase):
    def test_only_a_new_copy_fails(self):
        def holder(name):
            return f"[Used]\nclass {name}\n{{\n{COPIED}}}\n"

        one, two = tree(A=holder("A")), tree(A=holder("A"), B=holder("B"))
        self.assertEqual(1, len(problems(one, two)))
        self.assertEqual([], problems(two, two))


    def test_methods_that_differ_only_in_a_string_are_not_copies(self):
        def holder(name, text):
            return f"[Used]\nclass {name}\n{{\n{COPIED.replace('return values[0]', f'return Find({text})')}}}\n"

        for first, second in (('"a b"', '"ab"'), ('"}" + 1', '"}" + 2')):
            with self.subTest(first=first):
                self.assertEqual([], problems(tree(), tree(A=holder("A", first), B=holder("B", second))))


class SizeTests(unittest.TestCase):
    def test_only_a_file_that_crosses_the_line_limit_fails(self):
        small, large = tree(A="\n" * MAX_SOURCE_LINES), tree(A="\n" * MAX_SOURCE_LINES + "// end")
        self.assertEqual(1, len(problems(small, large)))
        self.assertEqual([], problems(large, large))

    def test_moving_a_long_file_passes(self):
        text = "\n" * (MAX_SOURCE_LINES + 1)
        self.assertEqual([], problems(tree(Old=text), tree(New=text), moved={f"{ROOT}New.cs": f"{ROOT}Old.cs"}))

    def test_only_a_file_that_crosses_the_byte_limit_fails(self):
        within, over = {"docs/a.zip": MAX_FILE_BYTES}, {"docs/a.zip": MAX_FILE_BYTES + 1}
        self.assertEqual(1, len(problems(tree(), tree(), {}, over)))
        self.assertEqual(1, len(problems(tree(), tree(), within, over)))
        self.assertEqual([], problems(tree(), tree(), over, over))


if __name__ == "__main__":
    unittest.main()
