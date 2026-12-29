# Turns originals into the files the site serves.
#   python -I website/tools/images.py <clay originals dir> <screenshots dir>
# <screenshots dir> holds zh-Hans/ and en/, as written by shots.ps1.
import sys
from pathlib import Path
from PIL import Image, ImageChops, ImageDraw, ImageFilter, ImageFont

site = Path(__file__).resolve().parent.parent
repo = site.parent
clay, screens = Path(sys.argv[1]), Path(sys.argv[2])
assets = site / "public" / "assets"
img, shots = assets / "img", assets / "shots"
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


def fit(im, width):
    return im if im.width <= width else im.resize((width, round(im.height * width / im.width)), Image.LANCZOS)


def webp(im, target, quality=84):
    im.save(target, "WEBP", quality=quality, method=6)


desk = whiten(Image.open(clay / "clay-desk.png").convert("RGB"))
webp(fit(desk, 1536), img / "clay-desk.webp")
webp(fit(desk, 768), img / "clay-desk-768.webp")
for f in sorted(clay.glob("clay-*.png")):
    if f.stem == "clay-desk":
        continue
    webp(fit(Image.open(f).convert("RGBA"), 900 if f.stem == "clay-house" else 560), img / f"{f.stem}.webp")

wanted = ("simple-home", "classic-home", "simple-clean")
for lang in ("zh-Hans", "en"):
    for name in wanted:
        for theme in ("light", "dark"):
            if name == "simple-clean" and theme == "dark":
                continue
            im = Image.open(screens / lang / f"{name}-{theme}.png").convert("RGB")
            webp(fit(im, 1280), shots / f"{lang}-{name}-{theme}.webp", 90)

icon = Image.open(repo / "src" / "OpenPCManager.App" / "Assets" / "AppIcon.ico")
icon.size = max(icon.info["sizes"])
icon.load()
icon = icon.convert("RGBA")
for size, name in ((32, "favicon-32.png"), (192, "icon-192.png")):
    icon.resize((size, size), Image.LANCZOS).save(assets / name, optimize=True)
touch = Image.new("RGB", (180, 180), "#fff6ea")
touch.paste(icon.resize((140, 140), Image.LANCZOS), (20, 20), icon.resize((140, 140), Image.LANCZOS))
touch.save(assets / "apple-touch-icon.png", optimize=True)

# Share cards. Text is drawn with the Windows UI font of the machine that builds them.
fonts = Path(r"C:\Windows\Fonts")
bold = lambda size: ImageFont.truetype(str(fonts / "msyhbd.ttc"), size)
plain = lambda size: ImageFont.truetype(str(fonts / "msyh.ttc"), size)
cards = {
    "zh-CN": ("开放电脑管家", ["装给家里人，", "也放心。"], "免费 · 开源 · Windows 11"),
    "en": ("OpenPCManager", ["Safe enough for", "the whole family."], "Free · Open source · Windows 11"),
}
for lang, (brand, lines, foot) in cards.items():
    card = Image.new("RGB", (1200, 630), (255, 255, 255))
    art = fit(desk, 690)
    feather = Image.new("L", art.size, 0)
    ImageDraw.Draw(feather).rectangle((12, 6, art.width - 12, art.height - 12), fill=255)
    card.paste(art, (540, (630 - art.height) // 2), feather.filter(ImageFilter.GaussianBlur(5)))
    # Multiply onto cream so the card matches the site.
    card = ImageChops.multiply(card, Image.new("RGB", card.size, "#fff6ea"))
    draw = ImageDraw.Draw(card)
    mark = icon.resize((64, 64), Image.LANCZOS)
    card.paste(mark, (70, 76), mark)
    draw.text((148, 88), brand, font=bold(32), fill="#173058")
    size = 66 if lang == "zh-CN" else 52
    for i, line in enumerate(lines):
        draw.text((70, 226 + i * (size + 26)), line, font=bold(size), fill="#173058" if i == 0 else "#2268cc")
    draw.text((70, 508), foot, font=plain(26), fill="#51668c")
    card.save(assets / f"og-{lang}.png", optimize=True)

total = sum(f.stat().st_size for f in assets.rglob("*") if f.is_file())
print(f"{len(list(img.iterdir()))} images, {len(list(shots.iterdir()))} screenshots, {total / 1e6:.2f} MB of assets")
