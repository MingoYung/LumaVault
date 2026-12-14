"""Draw the native Luma input status marks. Run with Python and Pillow."""
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw


SIZES = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
OUTPUT = Path(__file__).resolve().parent


def draw_mark(name, size):
    # Design coordinates follow the 16px grid used by the taskbar at 100% DPI.
    canvas = Image.new("RGBA", (size * 8, size * 8))
    scale = canvas.width / 16
    pen = ImageDraw.Draw(canvas)

    def points(coordinates):
        return [round(value * scale) for value in coordinates]

    def rect(coordinates, radius, color):
        pen.rounded_rectangle(points(coordinates), radius=round(radius * scale), fill=color)

    def face(vertices, color):
        pen.polygon(points(vertices), fill=color)

    if name == "profile":
        # The TSF brand stays on a white plate. Leave enough white inside the
        # prism that the two folds remain separate in the 16 px rendering.
        rect((.55, .55, 15.40, 15.40), 3.35, (0, 0, 0, 128))
        rect((1.45, 1.45, 14.5, 14.5), 2.50, "white")
        face((2.6, 6.4, 8, 3.15, 13.4, 6.4, 8, 9.65), "black")
        face((4.95, 6.4, 8, 4.61, 11.05, 6.4, 8, 8.19), "white")
        face((2.95, 8.52, 8, 11.50, 13.05, 8.52, 13.05, 10.08,
              8, 13.06, 2.95, 10.08), "black")
    else:
        # Fluent mode indicators sit directly on the taskbar. A translucent
        # keyline around the glyph keeps it legible on pale taskbar materials.
        if name == "zh":
            rect((2.65, 4.68, 13.35, 11.20), .55, "white")
            rect((4.12, 6.10, 11.88, 9.75), .10, (0, 0, 0, 0))
            rect((7.21, 2.1, 8.79, 13.90), .30, "white")
        elif name == "en":
            face((2.65, 13.30, 7.10, 2.62, 8.90, 2.62, 13.35, 13.30,
                  11.55, 13.30, 10.37, 10.33, 5.63, 10.33, 4.45, 13.30), "white")
            face((6.19, 8.85, 8, 4.36, 9.81, 8.85), (0, 0, 0, 0))
        else:
            raise ValueError("Unknown input indicator")
        # Draw at the target DPI before dilating; the keyline scales with the
        # glyph, and the glyph's interior holes receive the same treatment.
        mask = canvas.getchannel("A")
        inset = round(scale * .72)
        # Use a separable box dilation. Pillow's square MaxFilter kernel grows
        # with the icon size and is unnecessarily expensive on the 256 px icon.
        halo = mask
        for horizontal in (True, False):
            grown = 0
            while grown < inset:
                delta = min(grown + 1, inset - grown)
                dx, dy = (delta, 0) if horizontal else (0, delta)
                spread = ImageChops.lighter(ImageChops.offset(halo, dx, dy), ImageChops.offset(halo, -dx, -dy))
                halo = ImageChops.lighter(halo, spread)
                grown += delta
        base = Image.new("RGBA", canvas.size)
        base.putalpha(halo.point(lambda a: a // 2))
        canvas = Image.alpha_composite(base, canvas)
    return canvas.resize((size, size), Image.Resampling.LANCZOS)


if __name__ == "__main__":
    for mark in ("zh", "en", "profile"):
        images = [draw_mark(mark, side) for side in SIZES]
        images[-1].save(
            OUTPUT / f"luma-{mark}.ico",
            sizes=[(side, side) for side in SIZES],
            append_images=images[:-1],
        )
