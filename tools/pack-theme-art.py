# Turns the generated banners and icon sheets into the files the app embeds.
#   python -I tools/pack-theme-art.py <originals dir> [theme ...]
# Writes src/OpenPCManager.App/Assets/Themes/<id>/{day,night}.jpg and icons/<name>.png.
import shutil
import sys
from pathlib import Path
from PIL import Image, ImageEnhance

# Stand-ins while pictures are still missing (--interim): the night banner is the day one dimmed
# toward the style's dark tint, and missing second-sheet icons are the standard ones.
NIGHT_TINT = {"clay": "#14203A", "ink": "#141312", "pixel": "#1A1C2C", "neon": "#0A0814",
              "aurora": "#0E1024", "botanical": "#121A13", "riso": "#171A3D"}

SHEET_A = ["check", "security", "clean", "boost",
           "startup", "uninstall", "leftovers", "history",
           "settings", "files", "web", "hardware",
           "popups", "contextmenu", "services", "toolbox"]
SHEET_B = ["systemclean", "tidy", "similarimages", "duplicates",
           "dllpe", "hosts", "filehash", "filelock",
           "runtimes", "defenderadv", "envpath", "updates"]
SIZE = 160

repo = Path(__file__).resolve().parent.parent
themes = repo / "src" / "OpenPCManager.App" / "Assets" / "Themes"
interim = "--interim" in sys.argv
arguments = [a for a in sys.argv[1:] if a != "--interim"]
source = Path(arguments[0])
wanted = arguments[1:] or["clay", "ink", "pixel", "neon", "aurora", "botanical", "riso"]


def runs(filled, expected):
    """Splits a 1-D occupancy list into `expected` bands separated by its widest gaps."""
    spans, start = [], None
    for i, on in enumerate(filled + [False]):
        if on and start is None:
            start = i
        elif not on and start is not None:
            spans.append([start, i])
            start = None
    spans = [s for s in spans if s[1] - s[0] > 3]  # specks
    if len(spans) < expected:
        return None
    while len(spans) > expected:  # an icon made of separate parts: join across the narrowest gap
        gaps = [spans[i + 1][0] - spans[i][1] for i in range(len(spans) - 1)]
        i = gaps.index(min(gaps))
        spans[i:i + 2] = [[spans[i][0], spans[i + 1][1]]]
    return spans


def cells(sheet, columns, rows):
    mask = sheet.getchannel("A").point(lambda a: 255 if a > 48 else 0)
    w, h = sheet.size
    occupied = lambda box: mask.crop(box).getbbox() is not None
    bands = runs([occupied((0, y, w, y + 1)) for y in range(h)], rows)
    exact = bands is not None
    bands = bands or [[h * r // rows, h * (r + 1) // rows] for r in range(rows)]
    for top, bottom in bands:
        across = runs([occupied((x, top, x + 1, bottom)) for x in range(w)], columns)
        if across is None:
            across, exact = [[w * c // columns, w * (c + 1) // columns] for c in range(columns)], False
        for left, right in across:
            yield (left, top, right, bottom), exact


def icon(sheet, box):
    part = sheet.crop(box)
    tight = part.getchannel("A").point(lambda a: 255 if a > 16 else 0).getbbox()
    if tight is None:
        raise SystemExit("empty cell")
    part = part.crop(tight)
    side = round(max(part.size) * 1.06)
    square = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    square.paste(part, ((side - part.width) // 2, (side - part.height) // 2))
    return square.resize((SIZE, SIZE), Image.LANCZOS)


for theme in wanted:
    out = themes / theme
    (out / "icons").mkdir(parents=True, exist_ok=True)
    stand_ins = []
    for name in ("day", "night"):
        file = source / f"{theme}-{name}.png"
        if name == "night" and interim and not file.exists():
            day = Image.open(source / f"{theme}-day.png").convert("RGB")
            dimmed = ImageEnhance.Brightness(day).enhance(0.45)
            banner = Image.blend(dimmed, Image.new("RGB", day.size, NIGHT_TINT[theme]), 0.35)
            stand_ins.append("night banner")
        else:
            banner = Image.open(file).convert("RGB")
        banner.resize((1600, 600), Image.LANCZOS).save(out / f"{name}.jpg", quality=86, optimize=True)
    guessed = False
    for letter, names, rows in (("a", SHEET_A, 4), ("b", SHEET_B, 3)):
        file = source / f"{theme}-icons-{letter}.png"
        if letter == "b" and interim and not file.exists():
            for name in names:
                shutil.copyfile(themes.parent / "Icons" / f"{name}.png", out / "icons" / f"{name}.png")
            stand_ins.append("12 standard icons")
            continue
        sheet = Image.open(file).convert("RGBA")
        if sheet.getchannel("A").getextrema()[0] > 0:
            raise SystemExit(f"{theme} sheet {letter} has no transparency")
        for name, (box, exact) in zip(names, cells(sheet, 4, rows)):
            guessed |= not exact
            icon(sheet, box).save(out / "icons" / f"{name}.png", optimize=True)
    total = sum(f.stat().st_size for f in out.rglob("*") if f.is_file())
    print(f"{theme}: 2 banners, {len(list((out / 'icons').glob('*.png')))} icons, {total / 1e6:.2f} MB"
          + ("  (grid fallback used)" if guessed else "")
          + (f"  INTERIM: {', '.join(stand_ins)}" if stand_ins else ""))
