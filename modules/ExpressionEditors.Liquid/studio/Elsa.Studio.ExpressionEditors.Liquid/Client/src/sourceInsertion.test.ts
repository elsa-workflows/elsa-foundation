import { expect, it } from "vitest";
import { liquidSourceInsertion as adapter } from "./sourceInsertion";
const render = (source: string, position: number, head = position) => adapter.render({ alias: "data", memberPath: ["a.b", "", 'quoted"key', "class", "日本語"], source, selection: { anchor: position, head } });
it("wraps template text and leaves the caret ready for a filter", () => {
  const result = render("Hello ", 6);
  expect(result.supported).toBe(true);
  if (!result.supported) return;
  expect(result.insert).toContain('{{ data["a.b"]'); expect(result.insert).toContain('["日本語"] }}');
  expect(result.selection?.anchor).toBe(result.insert.length - 3);
});
it("inserts bare parameter access within an existing output", () => {
  const result = render("{{ old }}", 3, 6); expect(result.supported).toBe(true);
  if (result.supported) expect(result.insert.startsWith("data[")).toBe(true);
});
it.each([['{{ "text" }}', 6], ['{% assign x = value %}', 16], ['{% comment %}value{% endcomment %}', 15], ['{{ data | upcase }}', 12]])("preserves unsupported context %s", (source, position) => {
  expect(render(source as string, position as number)).toMatchObject({ supported: false });
});

it.each(["{% comment %}note", "{% raw %}note", '{{ "unfinished'])("preserves an unfinished lexical boundary: %s", source => {
  expect(render(source, source.length).supported).toBe(false);
});
it("supports a filter's value argument", () => { expect(render("{{ data | append: other }}", 18, 23).supported).toBe(true); });
it("gives a value that is picked right after another one an output of its own", () => {
  let source = "Hello ", caret = source.length;
  for (const alias of ["first", "second", "third"]) {
    const result = adapter.render({ alias, memberPath: [], source, selection: { anchor: caret, head: caret } });
    if (!result.supported) throw new Error(result.reason);
    source = source.slice(0, caret) + result.insert + source.slice(caret);
    caret += result.selection!.head;
  }
  expect(source).toBe("Hello {{ first }}{{ second }}{{ third }}");
  expect(source.slice(caret)).toBe(" }}");
});
it.each([
  ["{{ old ^}}", "{{ old }}{{ data}}"], ["{{ old | append: ^ }}", "{{ old | append: data }}"],
  ["{{ old | append: other^ }}", "{{ old | append: other }}{{ data }}"], ["{{ old == ^ }}", "{{ old == data }}"],
  ["{{ old and ^ }}", "{{ old and data }}"], ["{{ old contains^ }}", "{{ old contains data }}"], ["{{ old.contains^ }}", "{{ old.contains }}{{ data }}"],
  ["{{ old == ^ and other }}", "{{ old == data and other }}"]
])("inserts at the caret in %s", (marked, expected) => {
  const caret = marked.indexOf("^"), source = marked.replace("^", "");
  const result = adapter.render({ alias: "data", memberPath: [], source, selection: { anchor: caret, head: caret } });
  expect(result.supported && source.slice(0, caret) + result.insert + source.slice(caret)).toBe(expected);
});
it.each(["{{ o^ld }}", "{{ ^old }}", "{{ old^ | upcase }}"])("refuses to run two values together in %s", marked => {
  expect(render(marked.replace("^", ""), marked.indexOf("^")).supported).toBe(false);
});
it("treats a selected space after a value as a caret", () => {
  const result = adapter.render({ alias: "data", memberPath: [], source: "{{ old }}", selection: { anchor: 6, head: 7 } });
  expect(result).toMatchObject({ supported: true, insert: " }}{{ data" });
});
it("refuses to replace a part of a value", () => {
  expect(render("{{ old }}", 3, 4).supported).toBe(false);
  expect(render("{{ old }}", 4, 6).supported).toBe(false);
});
