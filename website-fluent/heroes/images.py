# Pictures only the hero variants use.
#   python -I website-fluent/heroes/images.py <pictures dir> <hero screenshots dir>
import sys
from pathlib import Path
from PIL import Image

out = Path(__file__).resolve().parent / "img"
out.mkdir(exist_ok=True)
raw, screens = Path(sys.argv[1]), Path(sys.argv[2])


def webp(im, name, quality=90):
    im.save(out / f"{name}.webp", "WEBP", quality=quality, method=6)


def trimmed(im):
    return im.crop(im.getchannel("A").point(lambda a: 255 if a > 16 else 0).getbbox())


sheet = Image.open(raw / "startup.png").convert("RGBA")
# Asked for a 2:1 sheet, the service draws 3:2 and stretches it sideways. Put the shapes back.
if sheet.size == (2048, 1024):
    sheet = sheet.resize((1536, 1024), Image.LANCZOS)
w, h = sheet.size
for i in range(8):
    c, r = i % 4, i // 4
    part = trimmed(sheet.crop((w * c // 4, h * r // 2, w * (c + 1) // 4, h * (r + 1) // 2)))
    side = max(part.size)
    square = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    square.paste(part, ((side - part.width) // 2, (side - part.height) // 2))
    webp(square.resize((128, 128), Image.LANCZOS), f"startup-{i}")

glasses = trimmed(Image.open(raw / "glasses.png").convert("RGBA"))
webp(glasses.resize((560, round(glasses.height * 560 / glasses.width)), Image.LANCZOS), "glasses")

# The tray panel below its quick actions shows live readings of the PC it was drawn on, so only the top is used.
for theme in ("light", "dark"):
    tray = Image.open(screens / f"tray-{theme}.png").convert("RGBA")
    webp(tray.crop((0, 0, tray.width, 214)), f"tray-{theme}")
    for mode in ("memory", "network", "game", "overview"):
        webp(Image.open(screens / f"orb-{mode}-{theme}.png").convert("RGBA"), f"orb-{mode}-{theme}", 96)

# The desk scene sits on a 3:2 canvas, standing on its lower edge.
desk = trimmed(Image.open(raw / "fluent-desk.png").convert("RGBA"))
width = max(desk.width, round(desk.height * 1.5))
canvas = Image.new("RGBA", (width, round(width / 1.5)), (0, 0, 0, 0))
canvas.paste(desk, ((width - desk.width) // 2, canvas.height - desk.height))
webp(canvas.resize((1400, 933), Image.LANCZOS), "fluent-desk")

toys = Image.open(raw / "fluent-toys.png").convert("RGBA")
w, h = toys.size
for i, name in enumerate(("broom", "shield", "lens", "rocket")):
    part = trimmed(toys.crop((w * (i % 2) // 2, h * (i // 2) // 2, w * (i % 2 + 1) // 2, h * (i // 2 + 1) // 2)))
    side = max(part.size)
    square = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    square.paste(part, ((side - part.width) // 2, (side - part.height) // 2))
    webp(square.resize((480, 480), Image.LANCZOS), f"fluent-{name}")

# The app's own icons, for the sides of the desk.
icons = out.parent.parent.parent / "src" / "OpenPCManager.App" / "Assets" / "Icons"
for name in ("startup", "uninstall", "systemclean", "duplicates", "web",
             "hardware", "popups", "history", "services", "contextmenu"):
    webp(Image.open(icons / f"{name}.png").convert("RGBA"), f"app-{name}", 94)

print(f"{len(list(out.glob('*.webp')))} hero pictures")
