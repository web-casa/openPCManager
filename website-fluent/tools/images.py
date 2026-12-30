# Turns originals into the files the site serves.
#   python -I website-fluent/tools/images.py <pictures dir> <screenshots dir>
import sys
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

site = Path(__file__).resolve().parent.parent
repo = site.parent
raw, screens = Path(sys.argv[1]), Path(sys.argv[2])
assets = site / "public" / "assets"
img, shots = assets / "img", assets / "shots"
img.mkdir(parents=True, exist_ok=True)
shots.mkdir(parents=True, exist_ok=True)

THINGS = ["globe", "temp", "thumbs", "gpu", "appcache", "packages", "dump", "logs",
          "chat", "bookmark", "key", "photo", "folder", "code", "user", "game"]


def cells(sheet, columns, rows, names, size):
    """Cuts an icon sheet on its grid, then trims and squares each cell."""
    w, h = sheet.size
    for i, name in enumerate(names):
        c, r = i % columns, i // columns
        part = sheet.crop((w * c // columns, h * r // rows, w * (c + 1) // columns, h * (r + 1) // rows))
        box = part.getchannel("A").point(lambda a: 255 if a > 24 else 0).getbbox()
        if box is None:
            raise SystemExit(f"empty cell for {name}")
        part = part.crop(box)
        side = round(max(part.size) * 1.04)
        square = Image.new("RGBA", (side, side), (0, 0, 0, 0))
        square.paste(part, ((side - part.width) // 2, (side - part.height) // 2))
        square.resize((size, size), Image.LANCZOS).save(img / f"{name}.webp", "WEBP", quality=88, method=6)


def sheet(name):
    im = Image.open(raw / f"{name}.png").convert("RGBA")
    if im.getchannel("A").getextrema()[0] > 0:
        raise SystemExit(f"{name} has no transparency")
    # Asked for a 2:1 sheet, the service draws 3:2 and stretches it sideways. Put the shapes back.
    if im.size == (2048, 1024):
        im = im.resize((1536, 1024), Image.LANCZOS)
    return im


cells(sheet("things"), 4, 4, [f"thing-{n}" for n in THINGS], 128)
cells(sheet("scenarios"), 4, 2, [f"scene-{i}" for i in range(8)], 160)
for name in ("mica-light", "mica-dark"):
    Image.open(raw / f"{name}.png").convert("RGB").resize((1920, 1080), Image.LANCZOS).save(img / f"{name}.webp", "WEBP", quality=80, method=6)

# The first screen. The desk and the things on it are drawn on a flat key colour; run cutout.py on them first.
def cut_out(name):
    im = Image.open(raw / f"{name}.png").convert("RGBA")
    if im.getchannel("A").getextrema()[0] > 0:
        raise SystemExit(f"{name} has no transparency; run cutout.py on it")
    return im.crop(im.getchannel("A").point(lambda a: 255 if a > 16 else 0).getbbox())


def squared(im, side):
    square = Image.new("RGBA", (max(im.size),) * 2, (0, 0, 0, 0))
    square.paste(im, ((square.width - im.width) // 2, (square.height - im.height) // 2))
    return square.resize((side, side), Image.LANCZOS)


# The desk sits on a 3:2 canvas, standing on its lower edge.
desk = cut_out("fluent-desk")
width = max(desk.width, round(desk.height * 1.5))
canvas = Image.new("RGBA", (width, round(width / 1.5)), (0, 0, 0, 0))
canvas.paste(desk, ((width - desk.width) // 2, canvas.height - desk.height))
canvas.resize((1400, 933), Image.LANCZOS).save(img / "desk.webp", "WEBP", quality=90, method=6)

# Four things in a 2 x 2 grid.
toys = Image.open(raw / "fluent-toys.png").convert("RGBA")
w, h = toys.size
for i, name in enumerate(("broom", "shield", "lens", "rocket")):
    part = toys.crop((w * (i % 2) // 2, h * (i // 2) // 2, w * (i % 2 + 1) // 2, h * (i // 2 + 1) // 2))
    part = part.crop(part.getchannel("A").point(lambda a: 255 if a > 16 else 0).getbbox())
    squared(part, 480).save(img / f"toy-{name}.webp", "WEBP", quality=90, method=6)

# The app's own icons, for both sides of the desk.
for name in ("startup", "uninstall", "systemclean", "duplicates", "web",
             "hardware", "popups", "history", "services", "contextmenu"):
    source = repo / "src" / "OpenPCManager.App" / "Assets" / "Icons" / f"{name}.png"
    Image.open(source).convert("RGBA").save(img / f"app-{name}.webp", "WEBP", quality=94, method=6)

# sky-blue is the default style, so its screens carry no style in the name.
for f in sorted(screens.glob("*.png")):
    name = f.stem.replace("-sky-blue-", "-").replace("-simple-", "-simple-home-").replace("-classic-", "-classic-home-")
    screen = Image.open(f).convert("RGB")
    if screen.size != (2560, 1640):
        raise SystemExit(f"{f.name} is {screen.size}; render it with shots.ps1 at 2x")
    screen.save(shots / f"{name}.webp", "WEBP", quality=84, method=6)

icon = Image.open(repo / "src" / "OpenPCManager.App" / "Assets" / "AppIcon.ico")
icon.size = max(icon.info["sizes"])
icon.load()
icon = icon.convert("RGBA")
bbox = icon.getchannel("A").point(lambda a: 255 if a > 8 else 0).getbbox()
crop = icon.crop(bbox)
pad = max(1, round(max(crop.size) * 0.04))
side = max(crop.size) + pad * 2
square = Image.new("RGBA", (side, side), (0, 0, 0, 0))
square.paste(crop, ((side - crop.width) // 2, (side - crop.height) // 2))
square.save(site / "public" / "favicon.ico", format="ICO", sizes=[(16, 16), (32, 32), (48, 48)])
for fname, sz in (("favicon-16.png", 16), ("favicon-32.png", 32), ("logo.png", 96), ("icon-192.png", 192)):
    square.resize((sz, sz), Image.LANCZOS).save(assets / fname, optimize=True)
touch = Image.new("RGBA", (180, 180), "#f3f3f3")
touch.alpha_composite(square.resize((140, 140), Image.LANCZOS), (20, 20))
touch.convert("RGB").save(assets / "apple-touch-icon.png", optimize=True)

fonts = Path(r"C:\Windows\Fonts")
for key, brand, title, line, font in (
    ("zh", "开放电脑管家", ("电脑管家，", "本该这么安静。"), "不推销，不塞软件，只做你让它做的事。", "msyhbd.ttc"),
    ("en", "OpenPCManager", ("A PC manager", "should be this quiet."), "No upselling, no bundled software.", "segoeuib.ttf"),
):
    card = Image.open(raw / "mica-light.png").convert("RGBA").resize((1200, 675), Image.LANCZOS).crop((0, 0, 1200, 630))
    draw = ImageDraw.Draw(card)
    mark = icon.resize((64, 64), Image.LANCZOS)
    card.alpha_composite(mark, (80, 90))
    draw.text((160, 100), brand, font=ImageFont.truetype(str(fonts / font), 32), fill="#1a1a1a")
    for i, part in enumerate(title):
        draw.text((80, 215 + i * 112), part, font=ImageFont.truetype(str(fonts / font), 84 if key == "zh" else 76), fill="#0a0a0a")
    draw.text((82, 475), line, font=ImageFont.truetype(str(fonts / ("msyh.ttc" if key == "zh" else "segoeui.ttf")), 30), fill="#4a4a4a")
    card.convert("RGB").save(assets / f"og-{key}.png", optimize=True)

total = sum(f.stat().st_size for f in assets.rglob("*") if f.is_file())
print(f"{len(list(img.iterdir()))} images, {len(list(shots.iterdir()))} screens, {total / 1e6:.2f} MB")
