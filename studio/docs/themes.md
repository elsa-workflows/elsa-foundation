# Create and install a Studio theme

A theme gives Studio another style: colors, corners, shadows, the font of small headings and the logo. Layout, spacing and
components stay the same ([ADR 0024](adr/0024-give-studio-one-look.md)). Users pick one in the top bar or under
**Settings › Appearance**.

Studio ships with Workbench (the default), Rose, Orange, Yellow, Green, Violet and Graphite. You add your own with
configuration, and optionally a stylesheet and a logo. You don't rebuild Studio.

## 1. Define the theme

In the Studio host's `appsettings.json`:

```json
{
  "Studio": {
    "Appearance": {
      "Theme": "northstar",
      "Themes": {
        "northstar": {
          "Name": "Northstar",
          "Description": "Our company style.",
          "BaseTheme": "rose",
          "AccentColor": "#7a3e9d",
          "LogoUrl": "/branding/logo.svg",
          "StylesheetUrl": "/branding/theme.css"
        }
      }
    }
  }
}
```

The key, `northstar`, is the theme's id: letters, digits and hyphens, and not the id of a built-in theme. Every setting
is optional. A base theme and an accent color are enough for a complete theme.

| Setting | Effect |
|---|---|
| `Name`, `Description` | Text on the theme's card. The name defaults to the id. |
| `BaseTheme` | Built-in theme it starts from: `workbench` (default), `rose`, `orange`, `yellow`, `green`, `violet` or `graphite`. |
| `AccentColor` | Color of primary buttons, links, selection and focus, as `#rgb` or `#rrggbb`. Studio adjusts it until it is readable in light and dark. It defaults to the base theme's, and then to `Studio:Branding:AccentColor`. |
| `LogoUrl` | Replaces `Studio:Branding:LogoUrl` while this theme is in use. The same logo is used in light and dark, so pick one that is readable on both. |
| `StylesheetUrl` | CSS file for what an accent color can't express, see step 2. |

URLs are root-relative or HTTPS.

Two settings beside `Themes` decide what users get:

| Setting | Effect |
|---|---|
| `Theme` | Theme for users who haven't picked one. Without it that is Workbench, or the first of your own by id when the built-in ones are off. |
| `IncludeBuiltInThemes` | `false` offers only your own themes. When that leaves one, Studio doesn't show the choice. Use this to ship Studio in your company's style. |

## 2. Add a stylesheet

Skip this step when the base theme and an accent color are enough.

The stylesheet gives [design tokens](design-tokens.md#tokens) other values, once for light and once for dark. Leave out
the tokens you don't change. Those keep the values of the base theme.

```css
[data-studio-theme~="northstar"] {
  --studio-canvas: #f3f0f7;
  --studio-nav-bg: #2e1a3d;
  --studio-nav-text: #ffffff;
  --studio-nav-muted: #cdbfd8;
  --studio-nav-active: #533069;
  --studio-nav-active-text: #ffffff;
}

[data-studio-theme~="northstar"][data-theme-mode="dark"],
[data-studio-theme~="northstar"][data-studio-theme-preview="dark"] {
  --studio-canvas: #110d16;
  --studio-nav-bg: #1d1127;
}
```

- Match on your own id with `~=`. The last selector colors the preview on the theme's card.
- The colors for light also apply in dark, unless the base theme or your dark rule sets the token.
- Set tokens only. A rule on Studio's own class names can break with any update.
- Set the accent with `AccentColor`, not in the stylesheet: Studio then derives the hover, selection and dark variants.
- Studio can't check the values in a stylesheet. Check your text colors for a contrast of at least 4.5 to 1.

High contrast looks the same in every theme, except for the logo.

## 3. Install it

Studio serves everything in the host's `wwwroot` folder, to anyone and without sign-in. Restart Studio after changing
its configuration.

### In your own Studio host

Put `theme.css` and `logo.svg` in `wwwroot/branding/` of your host project, and the configuration in its
`appsettings.json`. See [custom hosting](custom-hosting.md) for the host itself.

### In a published Studio image

Mount the folder with the files, and set the configuration as environment variables. In a compose file:

```yaml
  studio:
    image: elsaworkflows/elsa-studio:${ELSA_VERSION}
    volumes:
      - ./branding:/app/wwwroot/branding:ro
    environment:
      Studio__Appearance__Theme: northstar
      Studio__Appearance__Themes__northstar__Name: Northstar
      Studio__Appearance__Themes__northstar__BaseTheme: rose
      Studio__Appearance__Themes__northstar__AccentColor: "#7a3e9d"
      Studio__Appearance__Themes__northstar__LogoUrl: /branding/logo.svg
      Studio__Appearance__Themes__northstar__StylesheetUrl: /branding/theme.css
```

For an image of your own, copy the files instead: `COPY branding/ /app/wwwroot/branding/`.

### As a NuGet package, to share it between hosts

Create a Razor class library (`dotnet new razorclasslib`), put the files in its `wwwroot` folder and pack it. A host
that references the package `Northstar.StudioTheme` serves them under `/_content/Northstar.StudioTheme/`:

```json
"LogoUrl": "/_content/Northstar.StudioTheme/logo.svg",
"StylesheetUrl": "/_content/Northstar.StudioTheme/theme.css"
```

The host still defines the theme in its configuration, under the id that the stylesheet matches on. This needs a host
you build yourself. The package feeds of a published image are for modules.

## 4. Check it

1. Open **Settings › Appearance** and pick the theme, or see that it is already the default.
2. Look at a list, a workflow and a dialog in light and in dark.
3. When the theme is missing, open `/studio-runtime.js` on the Studio host. It shows the themes that Studio received.
   A theme with an invalid id, or the id of a built-in theme, is left out.
4. When the colors or the logo are missing, open the two URLs in the browser. A logo that fails to load is replaced by
   the Elsa logo.

## What a theme doesn't cover

- **Product name, browser tab icon and header links** apply to the whole host: see [branding](branding.md).
- **The sign-in page** belongs to the identity backend and doesn't follow the theme. It has its own name, logo and
  style, and you can replace it completely: see [the credential page](branding.md#configure-the-actual-credential-page).

The [branded-host example](../examples/branded-host/README.md) has a complete theme.
