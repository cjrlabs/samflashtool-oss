# SamFlashTool brand

**Mark:** a lightning bolt (flashing) on a rounded square. Same geometry as `LogoMark` in
`src/SamLoader.Gui/Styles/Tokens.axaml`; the sidebar draws it in the accent colour with the bolt cut out.
**Wordmark:** "SamFlashTool" set in Inter SemiBold next to the mark (no outlined lockup yet).

## Files

| File | Use |
|---|---|
| `mark.svg` | Symbol: white bolt on brand blue, for light backgrounds |
| `mark-dark.svg` | Symbol for dark backgrounds: dark bolt on light blue |
| `mark-white.svg`, `mark-black.svg` | One colour, bolt cut out (reversed / print) |
| `app.ico` | Windows icon 16–256 px (copy of `src/SamLoader.Gui/Assets/app.ico`, built by `build/make-icon.py`) |
| `web/` | `favicon.ico`, `favicon.svg`, PNG icons, `apple-touch-icon.png` (full bleed), `maskable-512.png`, `site.webmanifest`, `head-snippet.html` |
| `build_kit.py` | Rebuilds everything here (needs Pillow) |

## Colours

| Name | HEX | Use |
|---|---|---|
| Brand blue | `#0066CC` | Mark, accent on light backgrounds |
| Light blue | `#4DA3FF` | Mark and accent on dark backgrounds |
| Ink | `#1D1D1F` | Text on light backgrounds |
| Paper | `#F5F5F7` | Light background, text on dark backgrounds |

## Rules

- Clear space: at least the width of the bolt's tip area (≈ 1/6 of the mark) on every side.
- Minimum size 16 px. Do not rotate, recolour outside the table, add effects, or put the mark on busy photos.
- No Samsung logos, product photos or the SamsungOne font next to the mark. SamFlashTool is an independent project.
