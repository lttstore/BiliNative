"""Draws the app icon: a tilted white B with a blue shadow on a pink tile.

Usage: python tools/icons/draw_icons.py [output .ico path]
Writes src/BiliNative.App/Assets/AppIcon.ico by default.
"""

import sys
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw

MASTER = 1024
ICO_SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]

PINK_LIGHT = (255, 150, 180)
PINK_DEEP = (236, 84, 132)
BLUE = (0, 174, 236)
WHITE = (255, 255, 255)


def gradient(top_left, bottom_right):
    """Diagonal linear gradient from the top-left to the bottom-right corner."""
    ramp = Image.linear_gradient("L").resize((MASTER * 2, MASTER * 2)).rotate(45, resample=Image.BICUBIC)
    offset = MASTER // 2
    ramp = ramp.crop((offset, offset, offset + MASTER, offset + MASTER))
    low, high = ramp.getextrema()
    ramp = ramp.point(lambda v: round((v - low) * 255 / max(1, high - low)))
    start = Image.new("RGB", (MASTER, MASTER), top_left)
    end = Image.new("RGB", (MASTER, MASTER), bottom_right)
    return Image.composite(end, start, ramp)


def solid(color):
    return Image.new("RGB", (MASTER, MASTER), color)


def tile_mask(margin=40, radius=228):
    mask = Image.new("L", (MASTER, MASTER), 0)
    ImageDraw.Draw(mask).rounded_rectangle((margin, margin, MASTER - margin, MASTER - margin), radius, fill=255)
    return mask


def letter_mask():
    """Capital B built from a stem and two bowls."""
    mask = Image.new("L", (MASTER, MASTER), 0)
    d = ImageDraw.Draw(mask)
    d.rounded_rectangle((292, 190, 500, 834), 48, fill=255)
    d.rounded_rectangle((340, 190, 690, 540), 174, fill=255, corners=(False, True, True, False))
    d.rounded_rectangle((340, 424, 748, 834), 202, fill=255, corners=(False, True, True, False))
    d.rounded_rectangle((420, 314, 566, 420), 53, fill=0)
    d.rounded_rectangle((420, 548, 620, 710), 81, fill=0)
    return ImageChops.offset(mask, -8, 0)


def placed(mask, scale, angle):
    """The mask scaled about the canvas centre and rotated."""
    size = round(MASTER * scale)
    out = Image.new("L", (MASTER, MASTER), 0)
    out.paste(mask.resize((size, size), Image.LANCZOS), ((MASTER - size) // 2, (MASTER - size) // 2))
    return out.rotate(angle, resample=Image.BICUBIC)


def draw_icon():
    canvas = Image.new("RGBA", (MASTER, MASTER), (0, 0, 0, 0))
    canvas.paste(gradient(PINK_LIGHT, PINK_DEEP), (0, 0), tile_mask())
    letter = placed(letter_mask(), scale=0.94, angle=9)
    canvas.paste(solid(BLUE), (0, 0), ImageChops.offset(letter, 34, 34))
    canvas.paste(solid(WHITE), (0, 0), letter)
    return canvas


def main():
    default = Path(__file__).resolve().parents[2] / "src" / "BiliNative.App" / "Assets" / "AppIcon.ico"
    out = Path(sys.argv[1]) if len(sys.argv) > 1 else default
    out.parent.mkdir(parents=True, exist_ok=True)
    draw_icon().save(out, sizes=[(s, s) for s in ICO_SIZES])
    print(f"wrote {out}")


if __name__ == "__main__":
    main()
