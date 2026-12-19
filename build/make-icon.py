"""Renders src/SamLoader.Gui/Assets/app.ico from the logo mark (Styles/Tokens.axaml, "LogoMark").

The logo is drawn on a 20x20 grid: a rounded square (1..19, corner radius 3) with a lightning bolt. For the icon the
square fills the canvas and the bolt is white instead of cut out, so it reads on any taskbar color.

Usage: python build/make-icon.py   (needs Pillow)
"""
from pathlib import Path

from PIL import Image, ImageDraw

ACCENT = (0x00, 0x66, 0xCC, 255)  # AccentColor (light theme)
WHITE = (255, 255, 255, 255)
BOLT = [(11, 3.5), (5.5, 11), (9.5, 11), (8.5, 16.5), (14.5, 8.5), (10.5, 8.5)]
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
SUPERSAMPLE = 1024


def render(size: int) -> Image.Image:
    big = Image.new("RGBA", (SUPERSAMPLE, SUPERSAMPLE), (0, 0, 0, 0))
    draw = ImageDraw.Draw(big)
    scale = SUPERSAMPLE / 18.0  # the square spans 1..19 on the logo grid

    def pt(x: float, y: float) -> tuple[float, float]:
        return ((x - 1) * scale, (y - 1) * scale)

    draw.rounded_rectangle([0, 0, SUPERSAMPLE - 1, SUPERSAMPLE - 1], radius=3 * scale, fill=ACCENT)
    draw.polygon([pt(x, y) for x, y in BOLT], fill=WHITE)
    return big.resize((size, size), Image.LANCZOS)


def main() -> None:
    out = Path(__file__).resolve().parent.parent / "src" / "SamLoader.Gui" / "Assets" / "app.ico"
    out.parent.mkdir(parents=True, exist_ok=True)
    images = [render(s) for s in SIZES]
    images[-1].save(out, format="ICO", sizes=[(s, s) for s in SIZES], append_images=images[:-1])
    print(f"wrote {out}")


if __name__ == "__main__":
    main()
