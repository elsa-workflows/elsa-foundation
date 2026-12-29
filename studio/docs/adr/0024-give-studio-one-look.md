# Give Studio one look

Studio has one visual design. A user chooses how bright it is: System, Light, Dark or High contrast. A host chooses one brand color, a name and a logo. There are no themes, workspace styles, palettes, layouts or navigation placements to choose from, and no Theme Builder or Theme Store.

The earlier decisions multiplied: eight built-in themes, five workspace styles, four layouts, four modes, two navigation placements and a sidebar tone, plus themes made by users. Nobody can review a screen in all of those combinations, so screens were built and checked in one or two and drifted apart in the rest. Modules had to know about layouts, materials and workspace styles to look right, which is more than a module author can be asked to learn. The project owner chose one design language that modules share over the freedom to restyle Studio (24 December 2026).

Three modes and one brand color are few enough to test. The browser tests check the text contrast of the main screens in every mode and with several brand colors. The brand color supplies the hue, and Studio sets the lightness per mode. Only filled primary buttons keep a bright brand color as it is, with dark text on it. So a host can't choose an accent that makes buttons unreadable. High contrast ignores the brand color.

The host still publishes the color scheme (`data-theme-mode`) and the exact mode (`data-theme-appearance`) separately on `<html>`, so a rule for dark also applies in high contrast. Modules style against the `--studio-*` variables alone; [design tokens](../design-tokens.md) is the contract.

A company that needs a different interface, not a different color, builds its own browser shell on the public SDK and components, as described in [custom hosting](../custom-hosting.md).

## Considered options

- Keep the themes and design each screen for one of them: the other combinations stay broken, and modules still have to support them.
- Reduce the list to two or three themes: every screen is still reviewed several times, for choices that do not help anyone automate a process.

This replaces ADR 0008, about who owns the Theme Store, and ADRs 0020 to 0023, which described modes per theme, layouts per theme, navigation placement and workspace styles.
