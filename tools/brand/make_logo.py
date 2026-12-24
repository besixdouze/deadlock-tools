"""Draws the Deadlock Tools logo and writes every file that is made from it.

    python tools/brand/make_logo.py          needs Pillow

The logo is the owner's: a dial with a cube held between two clamps. The shapes are here as numbers, so every size
comes from the same drawing. Two versions: the full one, and a simple one without the dial's marks and with wider gaps
for icons of 48 pixels and less, where the marks would only be a grey blur.

Writes:
  tools/brand/logo.svg, logo-small.svg            the drawings
  src/DeadlockTools.App/Assets/deadlock-tools.ico the icon of the program, its window and its installer
The paths in src/DeadlockTools.App/Views/LogoMark.axaml are the same ones; --paths prints them.
"""

import io
import math
import pathlib
import struct
import sys

ROOT = pathlib.Path(__file__).resolve().parents[2]
SIZE = 144                 # the drawing's width and height
C = SIZE / 2
CREAM = (0xEF, 0xDF, 0xC0)
EDGE, EDGE_ALPHA = (0x0A, 0x0B, 0x0B), 0.45
HEX = "#%02X%02X%02X" % CREAM


def polar(radius, degrees):
    a = math.radians(degrees)
    return C + radius * math.cos(a), C - radius * math.sin(a)


def mirrored(points):
    return [(SIZE - x, y) for x, y in points]


def flipped(points):
    return [(x, SIZE - y) for x, y in points]


def arc(radius, x0, x1, top=True, steps=48):
    """Points on the circle between two x values, for the raster and the check; the SVG uses a real arc."""
    y = lambda x: C - math.sqrt(max(radius ** 2 - (x - C) ** 2, 0)) * (1 if top else -1)
    return [(x0 + (x1 - x0) * i / steps, y(x0 + (x1 - x0) * i / steps)) for i in range(steps + 1)]


def shapes(small=False):
    """[(svg path, polygon)] of every piece."""
    outer, inner = C, 59.2 if not small else 56
    half, clamp = (16, 13) if not small else (19, 13.5)
    result = []

    # The ring: two halves, cut straight where the clamps go through
    x = C - half
    yo, yi = C - math.sqrt(outer ** 2 - half ** 2), C - math.sqrt(inner ** 2 - half ** 2)
    left = (f"M{x:g},{yo:.2f} A{outer:g},{outer:g} 0 0 0 {x:g},{SIZE - yo:.2f} L{x:g},{SIZE - yi:.2f} "
            f"A{inner:g},{inner:g} 0 0 1 {x:g},{yi:.2f} Z")
    a0, a1 = math.degrees(math.acos(-half / outer)), math.degrees(math.acos(-half / inner))
    ring = [polar(outer, a0 + (360 - 2 * a0) * i / 180) for i in range(181)] + \
           [polar(inner, 360 - a1 - (360 - 2 * a1) * i / 180) for i in range(181)]
    x2 = SIZE - x
    right = (f"M{x2:g},{yo:.2f} A{outer:g},{outer:g} 0 0 1 {x2:g},{SIZE - yo:.2f} L{x2:g},{SIZE - yi:.2f} "
             f"A{inner:g},{inner:g} 0 0 0 {x2:g},{yi:.2f} Z")
    result += [(left, ring), (right, mirrored(ring))]

    # The clamps: three steps and a notch for the cube's corner
    steps = [(clamp, 18.6), (9.1 if not small else 9.5, 27.1), (5.8 if not small else 6.5, 38.9)]
    apex = 35.6
    if small:
        steps[2], apex = (6.5, 36.0), 32.4
    body = [(C + steps[0][0], steps[0][1]), (C + steps[1][0], steps[0][1]), (C + steps[1][0], steps[1][1]),
            (C + steps[2][0], steps[1][1]), (C + steps[2][0], steps[2][1]), (C, apex)]
    body += [(SIZE - px, py) for px, py in reversed(body[:-1])]
    y = C - math.sqrt(outer ** 2 - clamp ** 2)
    line = " ".join(f"L{px:g},{py:g}" for px, py in body)
    low = " ".join(f"L{px:g},{SIZE - py:g}" for px, py in body)
    top = arc(outer, C - clamp, C + clamp) + body
    result += [(f"M{C - clamp:g},{y:.2f} A{outer:g},{outer:g} 0 0 1 {C + clamp:g},{y:.2f} {line} Z", top),
               (f"M{C - clamp:g},{SIZE - y:.2f} A{outer:g},{outer:g} 0 0 0 {C + clamp:g},{SIZE - y:.2f} {low} Z", flipped(top))]

    # The cube: three faces with even gaps
    if small:
        faces = [[(C, 39.4), (100.6, 55.6), (C, 71.8), (43.4, 55.6)], [(41, 60.6), (69.2, 76.8), (69.2, 105.4), (41, 89.2)]]
    else:
        faces = [[(C, 39.7), (98.2, 54.9), (C, 70), (45.8, 54.9)], [(44, 58), (70.3, 73.1), (70.3, 103.4), (44, 88)]]
    faces.append(mirrored(faces[1]))
    marks = []
    if not small:
        # The dial: a mark every 7.5 degrees between the clamps, longer at 30 and 60, a triangle at the sides
        for side in (0, 180):
            for i in range(-8, 9):
                a = side + i * 7.5
                if i == 0:
                    tip, base = 50.3, 56.2
                    s = 1 if side == 0 else -1
                    marks.append([(C + s * tip, C), (C + s * base, C - 2.95), (C + s * base, C + 2.95)])
                    continue
                r0, r1, w = (48.7, 56, 0.9) if i % 4 == 0 else (51.6, 56, 0.62)
                dx, dy = w * math.sin(math.radians(a)), w * math.cos(math.radians(a))
                (ax, ay), (bx, by) = polar(r0, a), polar(r1, a)
                marks.append([(ax - dx, ay - dy), (bx - dx, by - dy), (bx + dx, by + dy), (ax + dx, ay + dy)])
    for piece in faces + marks:
        result.append(("M" + " L".join(f"{px:.2f},{py:.2f}".replace(".00", "") for px, py in piece) + " Z", piece))
    return result


def path(small=False):
    return " ".join(d for d, _ in shapes(small))


def raster(size, small=False, colour=CREAM, edge=0.0):
    """The logo as an image with nothing behind it. edge: the width of a soft dark edge around every piece, as a part of
    the size. It does not show on a dark taskbar, and on a light one it keeps the cream from disappearing."""
    from PIL import Image, ImageDraw, ImageFilter
    over = 8
    big = size * over
    pad = round(big * edge)
    scale = (big - 2 * pad) / SIZE
    mask = Image.new("L", (big, big))
    draw = ImageDraw.Draw(mask)
    for _, polygon in shapes(small):
        draw.polygon([(pad + x * scale, pad + y * scale) for x, y in polygon], fill=255)
    image = Image.new("RGBA", (big, big), EDGE + (0,))
    if pad:
        image.putalpha(mask.filter(ImageFilter.MaxFilter(2 * pad + 1)).point(lambda value: round(value * EDGE_ALPHA)))
    mark = Image.new("RGBA", (big, big), colour + (255,))
    mark.putalpha(mask)
    image.alpha_composite(mark)
    return image.convert("RGBa").resize((size, size), Image.BOX).convert("RGBA")


def icon(sizes=(16, 20, 24, 32, 40, 48, 64, 128, 256)):
    images = []
    for size in sizes:
        data = io.BytesIO()
        raster(size, small=size <= 48, edge=0.025).save(data, "PNG")
        images.append(data.getvalue())
    head = struct.pack("<HHH", 0, 1, len(sizes))
    at = 6 + 16 * len(sizes)
    for size, data in zip(sizes, images):
        head += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(data), at)
        at += len(data)
    return head + b"".join(images)


def svg(small=False):
    return f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {SIZE} {SIZE}"><path fill="{HEX}" d="{path(small)}"/></svg>\n'


if __name__ == "__main__":
    if "--paths" in sys.argv:
        print(path(), path(small=True), sep="\n\n")
        sys.exit()
    here = pathlib.Path(__file__).parent
    (here / "logo.svg").write_text(svg(), encoding="utf-8", newline="\n")
    (here / "logo-small.svg").write_text(svg(small=True), encoding="utf-8", newline="\n")
    target = ROOT / "src/DeadlockTools.App/Assets/deadlock-tools.ico"
    target.write_bytes(icon())
    print("wrote", target, target.stat().st_size, "bytes, and the two drawings")
