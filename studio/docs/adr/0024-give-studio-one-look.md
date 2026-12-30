# Give Studio one look

Studio has one visual design: one layout, one spacing and one set of components. A user chooses how bright it is (System, Light, Dark or High contrast) and picks a theme. A theme is only a set of token values: colors, corners, shadows and the label font, for light and for dark, plus an optional logo. There are no workspace styles, layouts or navigation placements to choose from, and no Theme Builder or Theme Store.

A company that ships Studio in its own style adds a theme in the host's configuration, and can leave out the built-in ones ([branding](../branding.md)). The built-in themes have the same definition. Most of them are an accent color on Rose, so there are only three sets of neutral colors to keep readable: Workbench, Rose and Graphite.

The earlier decisions multiplied: eight built-in themes, five workspace styles, four layouts, four modes, two navigation placements and a sidebar tone, plus themes made by users. Nobody can review a screen in all of those combinations, so screens were built and checked in one or two and drifted apart in the rest. Modules had to know about layouts, materials and workspace styles to look right, which is more than a module author can be asked to learn. The project owner chose one design language that modules share over the freedom to restyle Studio (24 December 2026).

Themes that change only token values are few enough to test, because no screen has rules for a theme. The browser tests check the text contrast of the main screens in every mode, in every built-in theme and with several brand colors. The brand color supplies the hue, and Studio sets the lightness per mode. Only filled primary buttons keep a bright brand color as it is, with dark text on it. So a host can't choose an accent that makes buttons unreadable. High contrast ignores the brand color.

The host still publishes the color scheme (`data-theme-mode`) and the exact mode (`data-theme-appearance`) separately on `<html>`, so a rule for dark also applies in high contrast. Modules style against the `--studio-*` variables alone; [design tokens](../design-tokens.md) is the contract.

A company that needs a different interface, not a different style, builds its own browser shell on the public SDK and components, as described in [custom hosting](../custom-hosting.md).

## Considered options

- Keep the themes and design each screen for one of them: the other combinations stay broken, and modules still have to support them.
- One look without themes, as first decided on 24 December 2026: a company that ships Studio under its own name got only one color and a logo. The project owner asked for a few themes and for themes by integrators (30 December 2026).

This replaces ADR 0008, about who owns the Theme Store, and ADRs 0020 to 0023, which described modes per theme, layouts per theme, navigation placement and workspace styles.
