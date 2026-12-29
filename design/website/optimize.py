# Turns the generated originals and app screenshots into the WebP files the pages use.
#   python -I design/website/optimize.py <originals dir>
# <originals dir> holds raw/ (from generate.mjs) and shots/ (from openPCManager --screenshot).
import sys
from pathlib import Path
from PIL import Image

site = Path(__file__).resolve().parent
repo = site.parent.parent
src = Path(sys.argv[1])
img, shots = site / "assets" / "img", site / "assets" / "shots"
img.mkdir(parents=True, exist_ok=True)
shots.mkdir(parents=True, exist_ok=True)


def whiten(im):
    """Pushes the picture's backdrop to pure white so CSS multiply blends it into the page."""
    w, h = im.size
    corners = [im.crop((x, y, x + 24, y + 24)).resize((1, 1), Image.BOX).getpixel((0, 0))
               for x in (0, w - 24) for y in (0, h - 24)]
    lut = []
    for band in range(3):
        white = max(1, min(c[band] for c in corners) - 3)
        lut += [min(255, round(v * 255 / white)) for v in range(256)]
    return im.point(lut)


def save(source, target, width, quality=82):
    im = Image.open(source)
    im = im.convert("RGBA" if "A" in im.mode or "transparency" in im.info else "RGB")
    if Path(source).stem == "clay-desk":
        im = whiten(im.convert("RGB"))
    if im.width > width:
        im = im.resize((width, round(im.height * width / im.width)), Image.LANCZOS)
    im.save(target, "WEBP", quality=quality, method=6)


widths = {"sky": 2048, "glass": 2048, "ledger": 1200, "spec": 800, "clay": 720, "riso": 900}
for f in sorted((src / "raw").glob("*.png")):
    width = 1536 if f.stem == "clay-desk" else widths[f.stem.split("-")[0]]
    save(f, img / f"{f.stem}.webp", width, 86 if f.stem.startswith("glass") else 82)

art = repo / "src" / "OpenPCManager.App" / "Assets"
find = lambda name: next(art.rglob(name))
save(repo / "design" / "art" / "fair-day.png", img / "sky-day.webp", 2048)
save(find("fair-night.jpg"), img / "sky-night.webp", 2048)
for kind in ("clear", "fair", "overcast"):
    save(find(f"{kind}-day.jpg"), img / f"w-{kind}.webp", 2048, 86)

for f in sorted((src / "shots").glob("*.png")):
    save(f, shots / f"{f.stem}.webp", 1280, 90)

icon = Image.open(art / "AppIcon.ico")
icon.size = max(icon.info["sizes"])
icon.load()
icon.convert("RGBA").save(site / "assets" / "icon.png", optimize=True)

total = sum(f.stat().st_size for f in (site / "assets").rglob("*") if f.is_file())
print(f"{len(list(img.glob('*')))} images, {len(list(shots.glob('*')))} screenshots, {total / 1e6:.1f} MB")
