import axe from "axe-core";

const modes = [
  { name: "light", mode: "light", appearance: "light" },
  { name: "dark", mode: "dark", appearance: "dark" },
  { name: "high contrast", mode: "dark", appearance: "high-contrast" }
];
const sizes = [{ width: 1440, height: 900 }, { width: 390, height: 844 }];

export async function checkStudioPage(page) {
  const original = page.viewportSize();
  const problems = [];
  // A host's content security policy can refuse a script element, but not this.
  await page.evaluate(axe.source);
  try {
    for (const size of sizes) {
      await page.setViewportSize(size);
      for (const { name, mode, appearance } of modes) {
        const found = await page.evaluate(inspect, { mode, appearance });
        problems.push(...found.map(problem => `${name}, ${size.width} px: ${problem}`));
      }
    }
  }
  finally { if (original) await page.setViewportSize(original); }
  if (problems.length > 0) throw new Error(`The page breaks the Studio design rules:\n${problems.join("\n")}`);
}

/* global document, window */
/** Runs in the browser. */
async function inspect({ mode, appearance }) {
  const root = document.documentElement;
  const before = { themeMode: root.dataset.themeMode, themeAppearance: root.dataset.themeAppearance };
  Object.assign(root.dataset, { themeMode: mode, themeAppearance: appearance });
  try {
    // Axe reads the colors at once, so a transition between two modes would give it a color in between.
    document.getAnimations().forEach(animation => animation.playState === "running" && animation.effect?.getComputedTiming().iterations !== Infinity && animation.finish());
    const { violations } = await window.axe.run(document, { resultTypes: ["violations"] });
    const problems = violations
      .filter(({ impact }) => impact === "serious" || impact === "critical")
      .map(({ help, nodes }) => `${help}: ${nodes.map(({ target }) => target.join(" ")).join(", ")}`);
    if (root.scrollWidth > root.clientWidth) problems.push(`the page scrolls sideways by ${root.scrollWidth - root.clientWidth} px`);
    return problems;
  }
  finally {
    for (const [key, value] of Object.entries(before)) {
      if (value === undefined) delete root.dataset[key];
      else root.dataset[key] = value;
    }
  }
}
