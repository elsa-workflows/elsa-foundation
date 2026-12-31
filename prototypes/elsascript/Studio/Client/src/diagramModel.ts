// Shared by the browser playground and Studio. Keep the original syntax objects for source mapping.
import type { useScriptGroups } from "./useScriptGroups";
import type { Step } from "./module";

export function presentation(step: Step) {
  const { kind, label } = step;
  if (kind === "decision")
    return { title: label.replace(/^If /, "") + "?", icon: "GitBranch", tint: "amber" };
  if (kind === "parallel" || kind === "sequence" || kind === "localActivity")
    return { title: label, icon: "Layers", tint: "blue" };
  if (kind === "group" || kind === "loop") return { title: label, icon: "Repeat", tint: "blue" };
  if (label === "requestApproval") return { title: label, icon: "UserRound", tint: "purple" };
  if (label === "delay" || label === "Delay") return { title: label, icon: "Timer", tint: "amber" };
  if (kind === "step") return { title: label, icon: "CornerDownLeft", tint: "green" };
  return { title: label, icon: "Code", tint: "blue" };
}

function branchTitle(owner: Step, branch: Step, index: number) {
  return owner.kind === "decision" ? (index ? "No" : "Yes") : branch.label;
}

type Lane = { title: string; items: Item[]; step?: Step };
export type Groups = ReturnType<typeof useScriptGroups>;
type Group = { expanded: boolean; toggle(): void; items: Item[] };
export type Item = { group?: Group; step: Step; lanes: Lane[]; columns: number; ends: boolean };

export function sequence(steps: Step[], recorded = false, groups?: Groups, path = ""): Item[] {
  const nested = (children: Step[]) => sequence(children, recorded, groups, path);
  const result: Item[] = [];
  for (const step of steps) {
    if (step.kind === "block" || step.kind === "branch") {
      result.push(...nested(step.children));
      continue;
    }
    const local = step.kind === "localActivity";
    const body = local ? groups?.activities?.[step.label] : step.kind === "sequence" ? step : undefined;
    if (!recorded && groups && body) {
      if (local) result.push(...nested(step.children));
      // Include the call path so two invocations of one definition can be opened independently.
      const key = path + "/" + JSON.stringify([step.line, step.column, step.label]);
      const expanded = groups.expanded.has(key);
      const children = expanded || !local ? sequence(body.children, false, groups, key) : [];
      const items = expanded ? children : [];
      result.push({
        step,
        lanes: [],
        columns: width(items),
        ends: !local && !!children.at(-1)?.ends,
        group: { expanded, items, toggle: () => groups.toggle(key) },
      });
      continue;
    }
    const parts = step.children.filter((c) => c.kind !== "branch");
    const branches = step.children.filter((c) => c.kind === "branch");
    const lanes: Lane[] = branches.map((branch, index) => ({
      title: branchTitle(step, branch, index),
      step: branch,
      items: nested(branch.children),
    }));
    if (step.kind === "group" && parts.length && branches.length) {
      // A try body and its handler are alternatives. Extension blocks supply their own named slots.
      const body = parts.filter((p) => p.kind === "block");
      if (body.length) lanes.unshift({ title: "Body", items: nested(body) });
      result.push(...nested(parts.filter((p) => p.kind !== "block")));
    } else if (step.kind === "loop") {
      lanes.push({ title: "Body", items: nested(parts) }, { title: "Exit", items: [] });
    } else if (!recorded) {
      // Calls nested in a condition, argument or return value execute before their owner.
      result.push(...nested(parts));
    }
    const ends =
      !recorded &&
      ((step.kind === "step" && /^(Return\b|Throw$)/.test(step.label)) ||
        (step.kind === "decision" && lanes.length > 0 && lanes.every((lane) => lane.items.at(-1)?.ends)));
    result.push({
      step,
      lanes,
      columns: Math.max(
        1,
        lanes.reduce((sum, lane) => sum + width(lane.items), 0),
      ),
      ends,
    });
    if (recorded) result.push(...sequence(parts, true));
  }
  // An early return followed by a final expression is the other arm of a decision.
  // Leave longer continuations below the split to avoid an ever-widening staircase.
  let i = result.length - 1;
  while (i >= 0 && !result[i].lanes.length) i--;
  const item = result[i];
  if (item?.step.kind === "decision" && item.lanes.length === 2) {
    const [yes, no] = item.lanes;
    if (i < result.length - 1 && yes.items.at(-1)?.ends && !no.items.length && result.at(-1)?.ends) {
      no.items = result.splice(i + 1);
      item.ends = true;
    }
  }
  return result;
}

export function width(items: Item[]) {
  return items.reduce((largest, item) => Math.max(largest, item.columns), 1);
}
