"""Builds the SamFlashTool brand files from the logo mark (same geometry as "LogoMark" in Styles/Tokens.axaml).

Mark: a lightning bolt on a rounded square, on a 20x20 grid (square 1..19, corner radius 3).
Writes the SVG masters, the web icons (favicons, PNG icons, maskable icon, manifest, head snippet) and copies the
Windows icon from src/SamLoader.Gui/Assets/app.ico (built by build/make-icon.py).

Usage: python branding/build_kit.py   (needs Pillow)
"""
import json
import shutil
from pathlib import Path

from PIL import Image, ImageDraw

HERE = Path(__file__).resolve().parent
WEB = HERE / "web"

BLUE = "#0066CC"        # brand blue (light backgrounds, app accent light theme)
LIGHT_BLUE = "#4DA3FF"  # on dark backgrounds
INK = "#1D1D1F"
WHITE = "#FFFFFF"
BOLT = [(11, 3.5), (5.5, 11), (9.5, 11), (8.5, 16.5), (14.5, 8.5), (10.5, 8.5)]
BOLT_PATH = "M11 3.5 5.5 11H9.5L8.5 16.5 14.5 8.5H10.5Z"
SQUARE_PATH = "M4 1H16A3 3 0 0 1 19 4V16A3 3 0 0 1 16 19H4A3 3 0 0 1 1 16V4A3 3 0 0 1 4 1Z"


def svg(body: str, view: str = "1 1 18 18") -> str:
    return f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="{view}">{body}</svg>\n'


def filled(square: str, bolt: str) -> str:
    return svg(f'<rect x="1" y="1" width="18" height="18" rx="3" fill="{square}"/><path d="{BOLT_PATH}" fill="{bolt}"/>')


def cut_out(color: str) -> str:
    # One colour: the bolt is a hole in the square (even-odd), like the sidebar mark in the app.
    return svg(f'<path fill="{color}" fill-rule="evenodd" d="{SQUARE_PATH}{BOLT_PATH}"/>')


def hex_rgba(h: str) -> tuple[int, int, int, int]:
    return int(h[1:3], 16), int(h[3:5], 16), int(h[5:7], 16), 255


def render(size: int, maskable: bool = False, square: bool = False) -> Image.Image:
    ss = 1024
    big = Image.new("RGBA", (ss, ss), (0, 0, 0, 0))
    draw = ImageDraw.Draw(big)
    if maskable:
        # Full-bleed background, the bolt inside the 80 % safe zone.
        draw.rectangle([0, 0, ss, ss], fill=hex_rgba(BLUE))
        scale, offset = ss * 0.62 / 18.0, ss * 0.19
    elif square:
        # iOS rounds the corners itself; transparent corners would turn black.
        draw.rectangle([0, 0, ss, ss], fill=hex_rgba(BLUE))
        scale, offset = ss / 18.0, 0.0
    else:
        draw.rounded_rectangle([0, 0, ss - 1, ss - 1], radius=3 * ss / 18.0, fill=hex_rgba(BLUE))
        scale, offset = ss / 18.0, 0.0
    draw.polygon([((x - 1) * scale + offset, (y - 1) * scale + offset) for x, y in BOLT], fill=hex_rgba(WHITE))
    return big.resize((size, size), Image.LANCZOS)


def main() -> None:
    WEB.mkdir(parents=True, exist_ok=True)
    files = {
        HERE / "mark.svg": filled(BLUE, WHITE),
        HERE / "mark-dark.svg": filled(LIGHT_BLUE, INK),
        HERE / "mark-white.svg": cut_out(WHITE),
        HERE / "mark-black.svg": cut_out(INK),
        WEB / "favicon.svg": filled(BLUE, WHITE),
    }
    for path, text in files.items():
        path.write_text(text, encoding="utf-8")

    for name, size in [("favicon-16.png", 16), ("favicon-32.png", 32), ("favicon-48.png", 48),
                       ("icon-192.png", 192), ("icon-512.png", 512)]:
        render(size).save(WEB / name)
    render(180, square=True).save(WEB / "apple-touch-icon.png")
    render(512, maskable=True).save(WEB / "maskable-512.png")

    ico = HERE.parent / "src" / "SamLoader.Gui" / "Assets" / "app.ico"
    shutil.copyfile(ico, HERE / "app.ico")
    sizes = [16, 32, 48]
    imgs = [render(s) for s in sizes]
    imgs[-1].save(WEB / "favicon.ico", format="ICO", sizes=[(s, s) for s in sizes], append_images=imgs[:-1])

    manifest = {
        "name": "SamFlashTool",
        "icons": [
            {"src": "/icon-192.png", "sizes": "192x192", "type": "image/png"},
            {"src": "/icon-512.png", "sizes": "512x512", "type": "image/png"},
            {"src": "/maskable-512.png", "sizes": "512x512", "type": "image/png", "purpose": "maskable"},
        ],
        "theme_color": BLUE,
        "background_color": BLUE,
        "display": "standalone",
    }
    (WEB / "site.webmanifest").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    (WEB / "head-snippet.html").write_text(
        '<link rel="icon" href="/favicon.ico" sizes="48x48">\n'
        '<link rel="icon" href="/favicon.svg" type="image/svg+xml">\n'
        '<link rel="apple-touch-icon" href="/apple-touch-icon.png">\n'
        '<link rel="manifest" href="/site.webmanifest">\n'
        f'<meta name="theme-color" content="{BLUE}">\n', encoding="utf-8")
    print("brand files written to", HERE)


if __name__ == "__main__":
    main()
