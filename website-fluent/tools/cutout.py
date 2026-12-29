# The image service often refuses to draw on a transparent background, but readily draws on a flat
# key colour. This turns such a picture into one with real transparency.
#   python -I website-fluent/tools/cutout.py <picture.png> [...]      (needs Pillow and numpy)
# Each file is rewritten; the picture as drawn is kept beside it as <name>.drawn.png.
import shutil
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageChops, ImageFilter


def key_out(path, near=60, far=170):
    if Image.open(path).mode == "RGBA" and Image.open(path).getchannel("A").getextrema()[0] < 255:
        print(f"{path.name}: already transparent")
        return
    shutil.copyfile(path, path.with_name(f"{path.stem}.drawn.png"))
    im = Image.open(path).convert("RGB")
    # The backdrop actually drawn, read from the corners.
    w, h = im.size
    corners = [im.crop(box).resize((1, 1), Image.BOX).getpixel((0, 0))
               for box in ((0, 0, 24, 24), (w - 24, 0, w, 24), (0, h - 24, 24, h), (w - 24, h - 24, w, h))]
    key = tuple(sorted(channel)[1] for channel in zip(*corners))
    if not (key[0] > 180 and key[2] > 180 and key[1] < 90):
        raise SystemExit(f"{path.name}: backdrop is {key}, not the magenta that was asked for")

    # Magenta is red and blue without green: how much of that excess a pixel carries tells how much
    # backdrop shows through it. Blues and violets keep only a little, so they stay solid.
    r, g, b = im.split()
    excess = ImageChops.subtract(ImageChops.darker(r, b), g)
    strength = min(key[0], key[2]) - key[1]
    low, high = near * strength // 255, far * strength // 255
    alpha = excess.point(lambda v: 255 if v <= low else 0 if v >= high else (high - v) * 255 // (high - low))
    alpha = alpha.filter(ImageFilter.MinFilter(3)).filter(ImageFilter.GaussianBlur(0.8))

    # The pixels along the edge are tinted by the backdrop. Give them the colour found just inside the
    # object, which takes the pink off without greying objects that are violet themselves.
    inside = alpha.point(lambda v: 255 if v == 255 else 0).filter(ImageFilter.MinFilter(9))
    spread = lambda channel: np.asarray(channel.filter(ImageFilter.GaussianBlur(5)), np.float32)
    weight = spread(inside)
    bled = [np.clip(spread(ImageChops.multiply(c, inside)) * 255 / np.maximum(weight, 1), 0, 255) for c in (r, g, b)]
    # Only pixels pinker than that are changed, and parts too thin to have an inside keep their own colour.
    pinker = np.asarray(excess, np.float32) > np.minimum(bled[0], bled[2]) - bled[1] + 10
    use = (np.asarray(inside) == 0) & (weight > 12) & pinker
    colour = np.dstack([np.where(use, inner, np.asarray(c)) for inner, c in zip(bled, (r, g, b))])
    Image.fromarray(np.dstack([colour, np.asarray(alpha)]).astype(np.uint8), "RGBA").save(path)
    print(f"{path.name}: keyed out {key}")


for name in sys.argv[1:]:
    key_out(Path(name))
