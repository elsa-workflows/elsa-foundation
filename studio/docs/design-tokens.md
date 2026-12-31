# Studio design tokens

Every Studio screen and every module styles against one set of CSS variables, `--studio-*`, defined in
[`ui/src/tokens.css`](../ui/src/tokens.css). A module that uses only these variables follows light, dark
and high contrast, every theme and the host's brand color, without rules of its own.

A user picks the mode and the theme. A theme is a set of values for these tokens and changes nothing else
([ADR 0024](adr/0024-give-studio-one-look.md)). A host can [add its own](themes.md).

## Rules for module CSS

1. **Use a token for every color.** No hex, `rgb()`, `hsl()` or `oklch()` in `color`, `background`,
   `border*`, `box-shadow`, `outline`, `fill` or `stroke`. Allowed: `var(--studio-*)`, `color-mix()` over
   tokens, and the keywords `transparent`, `currentColor`, `inherit`, `unset`, `initial` and `none`.
   `pnpm lint:css` enforces this with `elsa/no-raw-color-literal`.
2. **Use only the variables defined in `tokens.css`.** Another module's variables, such as `--wf-*` or
   `--otel-*`, are private to that module. Text in a status color uses the `-fg` token, such as
   `--studio-warning-fg`; `--studio-warning` is a fill and too light to read. `elsa/studio-tokens` in
   `pnpm lint:css` checks both.
3. **Don't write rules per mode.** The tokens already change with it. The exception is something a token
   can't express, such as a thicker line in high contrast; key that on
   `html[data-theme-appearance="high-contrast"]`.
4. **Use the shared components first.** `@elsa-workflows/studio-ui` has the buttons, fields, tables, status
   chips and page layouts. Write CSS only for what is special about your screen. See
   [building a module UI](module-ui.md).

A fixed palette that must not follow the look, such as the ANSI terminal colors in Console Stream, disables
the lint rule around the smallest possible block and says why:

```css
/* stylelint-disable elsa/no-raw-color-literal -- ANSI palette: terminal codes map to fixed sRGB. */
.console-stream-ansi-fg-red { color: #c0392b; }
/* stylelint-enable elsa/no-raw-color-literal */
```

## Tokens

### Surfaces and text

| Token | Use |
| --- | --- |
| `--studio-canvas` | Outer workspace canvas behind cards and panels |
| `--studio-bg` | Page background |
| `--studio-surface` | Cards, panels, tables |
| `--studio-surface-sunken` | Recessed areas: table headers, dialog footers, code chips, recessed tracks |
| `--studio-surface-muted` | Subtle secondary wells and muted surfaces |
| `--studio-surface-raised` | Menus, dialogs, popovers, lifted controls |
| `--studio-text` | Main text |
| `--studio-text-muted` | Labels, descriptions, metadata |
| `--studio-text-subtle` | De-emphasized placeholders such as empty `—` cells |
| `--studio-border` | Separators and card borders |
| `--studio-edge-subtle` | Decorative separators |
| `--studio-edge-control` | Borders of fields and other controls |

### Accent, selection and focus

| Token | Use |
| --- | --- |
| `--studio-accent` | Links, icons, selected indicators, focus accents |
| `--studio-accent-text` | Text on `--studio-accent` |
| `--studio-accent-soft` | Tint behind an accent item |
| `--studio-action-primary-bg` | Filled primary buttons, switches that are on, active stepper circles |
| `--studio-action-primary-bg-hover` | Hovered filled primary buttons (maintains WCAG AA contrast across light, dark, high-contrast and branded themes) |
| `--studio-action-primary-fg` | Text and glyphs on `--studio-action-primary-bg`: dark on a bright brand color, otherwise white |
| `--studio-action-primary-mark` | The primary color where it must stand out from a surface by itself: checkboxes, radio buttons, progress bars, the border of a chosen card |
| `--studio-focus` | Focus ring border/outline color |
| `--studio-focus-ring` | Subtle outer focus halo (disabled in high contrast) |
| `--studio-control-highlight` | Subtle top inner sheen on glazed primary/danger controls (disabled in high contrast) |
| `--studio-row-hover`, `--studio-row-selected` | Rows in a list or table |

### Status

Each status has three tokens. Text on a tint or on a plain surface always uses the `-fg` one, because the fill
is not readable as small text.

| Status | Fill or border | Text on the fill | Text on a tint or surface |
| --- | --- | --- | --- |
| Success | `--studio-success` | `--studio-success-text` | `--studio-success-fg` |
| Warning | `--studio-warning` | `--studio-warning-text` | `--studio-warning-fg` |
| Danger | `--studio-danger` | `--studio-danger-text` | `--studio-danger-fg` |
| Information | `--studio-info` | `--studio-info-text` | `--studio-info-fg` |

Information is for a state that needs no attention, such as Running or Draft, and for neutral messages. Don't use the
accent for it: a host's brand color replaces the accent, and a red one would make Running look like Faulted.

`--studio-chart-1` to `--studio-chart-5` color series in charts. They carry no status.

### Type

| Token | Value | Use |
| --- | --- | --- |
| `--studio-font-ui` | Inter | Everything except code |
| `--studio-font-display` | Same as `--studio-font-ui` | Titles |
| `--studio-font-label` | Same as `--studio-font-ui` | Small headings in capitals |
| `--studio-font-mono` | JetBrains Mono | Code, ids, expressions |
| `--studio-page-title-size` | 20px | Page title |
| `--studio-section-title-size` | 15px | Section, dialog and card titles |
| `--studio-body-size` | 13px | Text, fields, buttons, table cells |
| `--studio-label-size` | 12px | Labels, table headers, metadata |
| `--studio-title-weight` | 600 | Titles |

### Spacing and density

`--studio-space-1`, `-2`, `-3`, `-4` and `-6` are 4, 8, 12, 16 and 24px. `--studio-page-gap` is the
gap between the sections of a page.

`--studio-control-height-sm` (28px), `--studio-control-height` (34px), `--studio-control-height-lg` (40px),
`--studio-row-height` (36px) and `--studio-table-header-height` (34px) are minimum heights. Content that wraps
makes a row taller.

### Shape, elevation and motion

- Corners: `--studio-radius-sm` (6px), `--studio-radius` (7px, controls and fields), `--studio-radius-md` (10px, cards and tables),
  `--studio-radius-lg` (12px, dialogs) and `--studio-radius-pill`.
- Elevation: `--studio-shadow-sm`, `-md`, `-lg` and `-xl`, plus `--studio-control-highlight` and `--studio-focus-ring`. Cards have a border, not a shadow; shadows are for
  things that float. High contrast disables shadows, sheens and focus halos, so whatever floats also needs a border.
- Motion: `--studio-transition` for hover and focus, `--studio-disclosure-duration` for expanding content. The
  latter is zero when the user prefers reduced motion.

### Navigation

These tokens belong to the shell. The sidebar has its own background, so they don't combine with the surface and text
tokens. A theme sets them; a module doesn't use them.

| Token | Use |
| --- | --- |
| `--studio-nav-bg` | Sidebar background |
| `--studio-nav-text`, `--studio-nav-muted` | Text and icons on it, for the current and the other areas |
| `--studio-nav-active`, `--studio-nav-active-text` | Background and text of the current area |

## Modes

The user picks a theme and System, Light, Dark or High contrast in the top bar or under Settings › Appearance. System
follows the operating system's contrast and color scheme preferences while they change. The host publishes the result on `<html>`:

| Attribute | Values |
| --- | --- |
| `data-theme-mode` | `light` or `dark`. High contrast is `dark`. |
| `data-theme-appearance` | `light`, `dark` or `high-contrast` |
| `data-studio-theme` | The theme's id, after the ids of the built-in themes it starts from. Absent in high contrast. Only a theme's own stylesheet matches on it. |

## Brand color

A host sets one color, and Studio derives the accent and its tint from it at a lightness that stays readable in
light and dark. Filled primary buttons keep a bright color, such as yellow or orange, and get dark text. Always
pair `--studio-action-primary-bg` with `--studio-action-primary-fg`, never with white. High contrast ignores it. In Studio this is `Studio:Branding:AccentColor`; see
[branding](branding.md).

## Outside Studio

A page that uses the shared components without the Studio host imports
`@elsa-workflows/studio-ui/styles.css`, or `tokens.css` for the variables of the default theme alone. It gets the light mode by
default. Set `data-theme-mode` and `data-theme-appearance` for another mode, and set `--studio-brand` together with the attribute
`data-studio-brand` on `<html>` for a brand color. The page gives its `body` the background `--studio-bg`
and the color `--studio-text`. It loads the Inter and JetBrains Mono fonts itself;
without them the system fonts are used.

## Changes

The tokens in this document are stable: a rename or removal needs a major version of
`@elsa-workflows/studio-ui` and a migration note. A variable in `tokens.css` that isn't listed here is internal.
